using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCInfobaseServerInventory(OneCServerConnectionProfile Profile,
    IReadOnlyList<OneCClusterInfo> Clusters, string? Error, DateTimeOffset UpdatedAt, string? Warning = null);

public sealed class OneCInfobaseInventoryReader(IOneCInfobaseClient client)
{
    public const int DefaultMaxConcurrency = 3;

    public async Task<IReadOnlyList<OneCInfobaseServerInventory>> ReadAsync(
        IReadOnlyList<OneCServerConnectionProfile> profiles, Func<Guid, string?> credentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        using var gate = new SemaphoreSlim(DefaultMaxConcurrency);
        return await Task.WhenAll(profiles.Select(profile => ReadServerAsync(profile, credentials, gate, cancellationToken)));
    }

    public async IAsyncEnumerable<OneCInfobaseServerInventory> ReadEachAsync(
        IReadOnlyList<OneCServerConnectionProfile> profiles, Func<Guid, string?> credentials,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        if (profiles.Count == 0) yield break;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var linkedToken = linked.Token;
        var channel = Channel.CreateUnbounded<OneCInfobaseServerInventory>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        using var gate = new SemaphoreSlim(DefaultMaxConcurrency);

        var producer = ProduceAsync();
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(linkedToken))
            {
                yield return item;
            }

            await producer;
        }
        finally
        {
            linked.Cancel();
            try { await producer; }
            catch (OperationCanceledException) when (linkedToken.IsCancellationRequested) { }
            catch (Exception) when (linkedToken.IsCancellationRequested) { }
        }

        async Task ProduceAsync()
        {
            try
            {
                await Task.WhenAll(profiles.Select(async profile =>
                {
                    var result = await ReadServerAsync(profile, credentials, gate, linkedToken);
                    await channel.Writer.WriteAsync(result, linkedToken);
                }));
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
                throw;
            }
        }
    }

    private async Task<OneCInfobaseServerInventory> ReadServerAsync(
        OneCServerConnectionProfile profile, Func<Guid, string?> credentials,
        SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        string? password = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            password = credentials(profile.Id);
            var read = await client.ReadDetailedAsync(profile, password, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new(profile, read.Clusters, null, DateTimeOffset.Now, read.Warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var error = SecretRedactor.Redact(ex.Message, password);
            return new(profile, [], error, DateTimeOffset.Now);
        }
        finally { gate.Release(); }
    }
}

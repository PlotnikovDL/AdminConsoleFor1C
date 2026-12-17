using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCSessionServerInventory(
    OneCServerConnectionProfile Profile,
    OneCServerSessionSnapshot? Snapshot,
    string? Error);

public sealed class OneCServerSessionInventoryReader(IOneCServerSessionClient client)
{
    public const int DefaultMaxConcurrency = 3;

    public async IAsyncEnumerable<OneCSessionServerInventory> ReadEachAsync(
        IReadOnlyList<OneCServerConnectionProfile> profiles,
        Func<Guid, string?> credentials,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        if (profiles.Count == 0) yield break;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var linkedToken = linked.Token;
        var channel = Channel.CreateUnbounded<OneCSessionServerInventory>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        using var gate = new SemaphoreSlim(DefaultMaxConcurrency);

        var producer = ProduceAsync();
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(linkedToken))
                yield return item;
            await producer;
        }
        finally
        {
            linked.Cancel();
            try { await producer; }
            catch (Exception) when (linkedToken.IsCancellationRequested) { }
        }

        async Task ProduceAsync()
        {
            try
            {
                await Task.WhenAll(profiles.Select(async profile =>
                {
                    await gate.WaitAsync(linkedToken);
                    string? password = null;
                    OneCSessionServerInventory item;
                    try
                    {
                        linkedToken.ThrowIfCancellationRequested();
                        password = credentials(profile.Id);
                        var snapshot = await client.ReadAsync(profile, password, linkedToken);
                        linkedToken.ThrowIfCancellationRequested();
                        item = new(profile, snapshot, null);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !linkedToken.IsCancellationRequested)
                    {
                        linkedToken.ThrowIfCancellationRequested();
                        item = new(profile, null, SecretRedactor.Redact(ex.Message, password));
                    }
                    finally { gate.Release(); }

                    await channel.Writer.WriteAsync(item, linkedToken);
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
}

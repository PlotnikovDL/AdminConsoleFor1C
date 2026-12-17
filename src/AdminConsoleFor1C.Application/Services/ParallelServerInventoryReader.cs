using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Application.Services;

internal static class ParallelServerInventoryReader
{
    public const int DefaultMaxConcurrency = 3;

    public static async IAsyncEnumerable<TResult> ReadEachAsync<TSnapshot, TResult>(
        IReadOnlyList<OneCServerConnectionProfile> profiles,
        Func<Guid, string?> credentials,
        Func<OneCServerConnectionProfile, string?, CancellationToken, Task<TSnapshot>> readAsync,
        Func<OneCServerConnectionProfile, TSnapshot?, string?, TResult> createResult,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TSnapshot : class
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        if (profiles.Count == 0) yield break;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var linkedToken = linked.Token;
        var channel = Channel.CreateUnbounded<TResult>(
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
                    TResult item;
                    try
                    {
                        linkedToken.ThrowIfCancellationRequested();
                        password = credentials(profile.Id);
                        var snapshot = await readAsync(profile, password, linkedToken);
                        linkedToken.ThrowIfCancellationRequested();
                        item = createResult(profile, snapshot, null);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !linkedToken.IsCancellationRequested)
                    {
                        linkedToken.ThrowIfCancellationRequested();
                        item = createResult(profile, null, SecretRedactor.Redact(ex.Message, password));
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

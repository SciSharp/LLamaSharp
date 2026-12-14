using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LLama.Abstractions;
using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.Logging;

namespace LLama;

/// <summary>
/// Generate high dimensional embedding vectors from text
/// </summary>
public sealed partial class LLamaEmbedder
    : IDisposable
{
    /// <summary>
    /// Dimension of embedding vectors
    /// </summary>
    public int EmbeddingSize { get; private set; }

    /// <summary>
    /// LLama Context. When <c>keepContextAlive</c> is <c>false</c>, this context is disposed between calls to reduce memory usage.
    /// </summary>
    public LLamaContext Context { get; private set; }

    private readonly LLamaWeights _weights;
    private readonly IContextParams _params;
    private readonly ILogger? _logger;
    private readonly LLamaPoolingType _poolingType;
    private readonly bool _keepContextAlive;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private int _disposed;

    /// <summary>
    /// Create a new embedder, using the given LLamaWeights.
    /// The underlying <see cref="LLamaContext"/> is disposed between calls to reduce memory usage.
    /// </summary>
    /// <param name="weights"></param>
    /// <param name="params"></param>
    /// <param name="logger"></param>
    public LLamaEmbedder(LLamaWeights weights, IContextParams @params, ILogger? logger = null)
        : this(weights, @params, keepContextAlive: false, logger)
    {
    }

    /// <summary>
    /// Create a new embedder, using the given LLamaWeights
    /// </summary>
    /// <param name="weights"></param>
    /// <param name="params"></param>
    /// <param name="keepContextAlive">
    /// If <c>true</c>, keeps the underlying <see cref="LLamaContext"/> allocated for the lifetime of this embedder to avoid
    /// context re-creation overhead across calls. If <c>false</c>, disposes the context between calls to reduce memory usage.
    /// </param>
    /// <param name="logger"></param>
    public LLamaEmbedder(LLamaWeights weights, IContextParams @params, bool keepContextAlive, ILogger? logger = null)
    {
        if (weights is null)
            throw new ArgumentNullException(nameof(weights));
        if (@params is null)
            throw new ArgumentNullException(nameof(@params));
        if (@params.UBatchSize != @params.BatchSize)
            throw new ArgumentException("For non-causal models, batch size must be equal to ubatch size", nameof(@params));
        if (weights.NativeHandle is { HasEncoder: true, HasDecoder: true })
            throw new NotSupportedException("Computing embeddings in encoder-decoder models is not supported");

        _weights = weights;
        _params = @params;
        _logger = logger;
        _keepContextAlive = keepContextAlive;

        Context = weights.CreateContext(@params, logger);
        try
        {
            Context.NativeHandle.SetEmbeddings(true);
            EmbeddingSize = Context.EmbeddingSize;
            _poolingType = Context.NativeHandle.PoolingType;
        }
        catch
        {
            Context.Dispose();
            throw;
        }

        if (!_keepContextAlive)
            Context.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _semaphore.Wait();
        try
        {
            Context.Dispose();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Get high dimensional embedding vectors for the given text. Depending on the pooling type used when constructing
    /// this <see cref="LLamaEmbedder"/> this may return an embedding vector per token, or one single embedding vector for the entire string.
    /// </summary>
    /// <remarks>Embedding vectors are Euclidean (L2) normalized.</remarks>
    /// <param name="input"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentNullException"></exception>
    /// <exception cref="ArgumentException"></exception>
    /// <exception cref="RuntimeError"></exception>
    /// <exception cref="NotSupportedException"></exception>
    /// <exception cref="ObjectDisposedException"></exception>
    public async Task<IReadOnlyList<float[]>> GetEmbeddings(string input, CancellationToken cancellationToken = default) =>
        (await GetEmbeddingsWithTokenCount(input, cancellationToken).ConfigureAwait(false)).Embeddings;

    /// <summary>
    /// Get high dimensional embedding vectors and the tokenized input length for the given text. Depending on the pooling type used when
    /// constructing this <see cref="LLamaEmbedder"/> this may return an embedding vector per token, or one single embedding vector for the entire string.
    /// </summary>
    /// <remarks>Embedding vectors are Euclidean (L2) normalized.</remarks>
    /// <param name="input"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>A tuple containing the embedding vector(s) and the number of input tokens.</returns>
    /// <exception cref="ArgumentNullException"></exception>
    /// <exception cref="ArgumentException"></exception>
    /// <exception cref="RuntimeError"></exception>
    /// <exception cref="NotSupportedException"></exception>
    /// <exception cref="ObjectDisposedException"></exception>
    public async Task<(IReadOnlyList<float[]> Embeddings, int Tokens)> GetEmbeddingsWithTokenCount(string input, CancellationToken cancellationToken = default)
    {
        if (input is null)
            throw new ArgumentNullException(nameof(input));

        ThrowIfDisposed();

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            var context = AcquireContext(out var shouldDispose);
            try
            {
                return await GetEmbeddingsCore(context, new LLamaBatch(), input, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (shouldDispose)
                    context.Dispose();
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(LLamaEmbedder));
    }

    private LLamaContext AcquireContext(out bool shouldDispose)
    {
        if (_keepContextAlive)
        {
            if (Context.NativeHandle.IsClosed)
            {
                var keptContext = _weights.CreateContext(_params, _logger);
                try
                {
                    keptContext.NativeHandle.SetEmbeddings(true);
                }
                catch
                {
                    keptContext.Dispose();
                    throw;
                }

                Context = keptContext;
            }

            shouldDispose = false;
            return Context;
        }

        var context = _weights.CreateContext(_params, _logger);
        try
        {
            context.NativeHandle.SetEmbeddings(true);
        }
        catch
        {
            context.Dispose();
            throw;
        }

        shouldDispose = true;
        return context;
    }

    private async Task<(IReadOnlyList<float[]> Embeddings, int Tokens)> GetEmbeddingsCore(
        LLamaContext context,
        LLamaBatch batch,
        string input,
        CancellationToken cancellationToken)
    {
        // Clear any KV/memory state left over from a previous input when reusing a context
        context.NativeHandle.MemoryClear(true);

        // Add all of the tokens to the batch
        var tokens = context.Tokenize(input, special: true);
        if (tokens.Length == 0)
            throw new ArgumentException("Embedding prompt produced no tokens.", nameof(input));
        if (tokens.Length > context.ContextSize)
            throw new ArgumentException($"Embedding prompt is longer than the context window ({tokens.Length} > {context.ContextSize})", nameof(input));

        // Check if we should cancel the work, just before doing anything expensive (encode/decode)
        cancellationToken.ThrowIfCancellationRequested();

        // Evaluate prompt in batch-size chunks
        var n_past = 0;
        var batchSize = (int)context.Params.BatchSize;
        var hasEncoder = _weights.NativeHandle.HasEncoder;
        var hasDecoder = _weights.NativeHandle.HasDecoder;

        var poolingType = context.NativeHandle.PoolingType;
        var resultsCount = poolingType == LLamaPoolingType.None ? tokens.Length : 1;
        var results = new List<float[]>(resultsCount);

        for (var i = 0; i < tokens.Length; i += batchSize)
        {
            var n_eval = tokens.Length - i;
            if (n_eval > batchSize)
                n_eval = batchSize;

            batch.Clear();
            if (poolingType == LLamaPoolingType.None)
            {
                for (var j = 0; j < n_eval; j++)
                    batch.Add(tokens[i + j], n_past++, LLamaSeqId.Zero, true);
            }
            else
            {
                var isLastChunk = i + n_eval == tokens.Length;
                batch.AddRange(tokens.AsSpan(i, n_eval), n_past, LLamaSeqId.Zero, isLastChunk);
                n_past += n_eval;
            }

            // Run model
            switch (hasEncoder, hasDecoder)
            {
                case (true, false):
                    {
                        var result = await context.EncodeAsync(batch, cancellationToken).ConfigureAwait(false);
                        if (result != EncodeResult.Ok)
                            throw new RuntimeError($"Failed to encode: {result}");
                        break;
                    }

                case (false, true):
                    {
                        var result = await context.DecodeAsync(batch, cancellationToken).ConfigureAwait(false);
                        if (result != DecodeResult.Ok)
                            throw new RuntimeError($"Failed to decode: {result}");
                        break;
                    }

                default:
                    throw new NotSupportedException("Unsupported model type");
            }

            if (poolingType == LLamaPoolingType.None)
            {
                for (var j = 0; j < n_eval; j++)
                    results.Add(context.NativeHandle.GetEmbeddingsIth(j).ToArray());
            }
        }

        if (poolingType != LLamaPoolingType.None)
        {
            results.Add(context.NativeHandle.GetEmbeddingsSeq(LLamaSeqId.Zero).ToArray());
        }

        // Normalize the embeddings vector
        // https://github.com/ggerganov/llama.cpp/blob/2891c8aa9af17f4ff636ff3868bc34ff72b56e25/examples/embedding/embedding.cpp#L92
        foreach (var embedding in results)
        {
            embedding.EuclideanNormalization();
        }

        return (results, tokens.Length);
    }
}
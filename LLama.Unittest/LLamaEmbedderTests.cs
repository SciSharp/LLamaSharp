using LLama.Common;
using LLama.Extensions;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace LLama.Unittest;

public sealed class LLamaEmbedderTests
{
    private readonly ITestOutputHelper _testOutputHelper;

    public LLamaEmbedderTests(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;
    }

    private static float Dot(float[] a, float[] b)
    {
        Assert.Equal(a.Length, b.Length);
        return a.Zip(b, (x, y) => x * y).Sum();
    }

    private async Task CompareEmbeddings(string modelPath, bool keepContextAlive)
    {
        var @params = new ModelParams(modelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var embedder = keepContextAlive
            ? new LLamaEmbedder(weights, @params, keepContextAlive: true)
            : new LLamaEmbedder(weights, @params);

        var (catEmbeddings, catTokens) = await embedder.GetEmbeddingsWithTokenCount("The cat is cute");
        Assert.True(catTokens > 0);
        var cat = catEmbeddings.Single().EuclideanNormalization();
        Assert.DoesNotContain(float.NaN, cat);

        var (kittenEmbeddings, kittenTokens) = await embedder.GetEmbeddingsWithTokenCount("The kitten is cute");
        Assert.True(kittenTokens > 0);
        var kitten = kittenEmbeddings.Single().EuclideanNormalization();
        Assert.DoesNotContain(float.NaN, kitten);

        var (spoonEmbeddings, spoonTokens) = await embedder.GetEmbeddingsWithTokenCount("The spoon is not real");
        Assert.True(spoonTokens > 0);
        var spoon = spoonEmbeddings.Single().EuclideanNormalization();
        Assert.DoesNotContain(float.NaN, spoon);

        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;
        var metadata = generator.GetService<EmbeddingGeneratorMetadata>();
        Assert.NotNull(metadata);
        Assert.Equal(nameof(LLamaEmbedder), metadata.ProviderName);
        Assert.NotNull(metadata.DefaultModelId);
        Assert.NotEmpty(metadata.DefaultModelId);
        Assert.Equal(embedder.EmbeddingSize, metadata.DefaultModelDimensions);
        Assert.Same(embedder, generator.GetService<LLamaEmbedder>());
        Assert.Same(generator, generator.GetService<IEmbeddingGenerator<string, Embedding<float>>>());
        Assert.Null(generator.GetService<string>());

        if (keepContextAlive)
            Assert.Same(embedder.Context, generator.GetService<LLamaContext>());
        else
            Assert.Null(generator.GetService<LLamaContext>());

        var emptyEmbeddings = await generator.GenerateAsync([]);
        Assert.Empty(emptyEmbeddings);
        Assert.NotNull(emptyEmbeddings.Usage);
        Assert.Equal(0, emptyEmbeddings.Usage.InputTokenCount);
        Assert.Equal(0, emptyEmbeddings.Usage.TotalTokenCount);

        var embeddings = await generator.GenerateAsync(
        [
            "The cat is cute",
            "The kitten is cute",
            "The spoon is not real"
        ]);
        Assert.NotNull(embeddings.Usage);
        Assert.Equal(catTokens + kittenTokens + spoonTokens, embeddings.Usage.InputTokenCount);
        Assert.Equal(embeddings.Usage.InputTokenCount, embeddings.Usage.TotalTokenCount);

        Assert.All(cat.Zip(embeddings[0].Vector.Span.EuclideanNormalization()), e => Assert.Equal(e.First, e.Second, 0.001));
        Assert.All(kitten.Zip(embeddings[1].Vector.Span.EuclideanNormalization()), e => Assert.Equal(e.First, e.Second, 0.001));
        Assert.All(spoon.Zip(embeddings[2].Vector.Span.EuclideanNormalization()), e => Assert.Equal(e.First, e.Second, 0.001));

        _testOutputHelper.WriteLine($"Cat    = [{string.Join(",", cat.AsMemory().Slice(0, 7).ToArray())}...]");
        _testOutputHelper.WriteLine($"Kitten = [{string.Join(",", kitten.AsMemory().Slice(0, 7).ToArray())}...]");
        _testOutputHelper.WriteLine($"Spoon  = [{string.Join(",", spoon.AsMemory().Slice(0, 7).ToArray())}...]");

        var close = 1 - Dot(cat, kitten);
        var far = 1 - Dot(cat, spoon);

        _testOutputHelper.WriteLine("");
        _testOutputHelper.WriteLine($"Cat.Kitten (Close): {close:F4}");
        _testOutputHelper.WriteLine($"Cat.Spoon  (Far):   {far:F4}");

        Assert.True(close < far);
    }

    [Fact]
    public async Task EmbedCompareEmbeddingModel()
    {
        await CompareEmbeddings(Constants.EmbeddingModelPath, keepContextAlive: false);
    }

    [Fact]
    public async Task EmbedCompareEmbeddingModelKeepContextAlive()
    {
        await CompareEmbeddings(Constants.EmbeddingModelPath, keepContextAlive: true);
    }

    [Fact]
    public async Task EmbedCompareGenerativeModel()
    {
        await CompareEmbeddings(Constants.GenerativeModelPath2, keepContextAlive: false);
    }

    [Fact]
    public async Task EmbedCompareGenerativeModelKeepContextAlive()
    {
        await CompareEmbeddings(Constants.GenerativeModelPath2, keepContextAlive: true);
    }

    [Fact]
    public async Task KeepContextAliveMatchesOnDemandAndSupportsConcurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        var @params = new ModelParams(Constants.EmbeddingModelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var onDemand = new LLamaEmbedder(weights, @params);
        using var keepAlive = new LLamaEmbedder(weights, @params, keepContextAlive: true);

        var expectedCat = (await onDemand.GetEmbeddings("The cat is cute", ct)).Single();
        var expectedSpoon = (await onDemand.GetEmbeddings("The spoon is not real", ct)).Single();

        var results = await Task.WhenAll(
            keepAlive.GetEmbeddings("The cat is cute", ct),
            keepAlive.GetEmbeddings("The spoon is not real", ct),
            keepAlive.GetEmbeddings("The cat is cute", ct));

        Assert.All(expectedCat.Zip(results[0].Single()), e => Assert.Equal(e.First, e.Second, 0.001));
        Assert.All(expectedSpoon.Zip(results[1].Single()), e => Assert.Equal(e.First, e.Second, 0.001));
        Assert.All(expectedCat.Zip(results[2].Single()), e => Assert.Equal(e.First, e.Second, 0.001));
    }

    [Fact]
    public async Task DisposedEmbedderThrowsObjectDisposedException()
    {
        var ct = TestContext.Current.CancellationToken;
        var @params = new ModelParams(Constants.EmbeddingModelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        var embedder = new LLamaEmbedder(weights, @params, keepContextAlive: true);
        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;

        embedder.Dispose();
        embedder.Dispose();

        Assert.Null(generator.GetService<LLamaContext>());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => embedder.GetEmbeddings("The cat is cute", ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => embedder.GetEmbeddingsWithTokenCount("The cat is cute", ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => generator.GenerateAsync(["The cat is cute"], cancellationToken: ct));
    }

    [Fact]
    public async Task NullArgumentsThrowArgumentNullException()
    {
        var ct = TestContext.Current.CancellationToken;
        var @params = new ModelParams(Constants.EmbeddingModelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);

        Assert.Throws<ArgumentNullException>(() => new LLamaEmbedder(null!, @params));
        Assert.Throws<ArgumentNullException>(() => new LLamaEmbedder(weights, null!));

        using var embedder = new LLamaEmbedder(weights, @params);
        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;

        await Assert.ThrowsAsync<ArgumentNullException>(() => embedder.GetEmbeddings(null!, ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => embedder.GetEmbeddingsWithTokenCount(null!, ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => generator.GenerateAsync(null!, cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => generator.GenerateAsync(["The cat is cute", null!], cancellationToken: ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmbedderRecoversAfterErrors(bool keepContextAlive)
    {
        var ct = TestContext.Current.CancellationToken;
        var @params = new ModelParams(Constants.EmbeddingModelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var embedder = new LLamaEmbedder(weights, @params, keepContextAlive);
        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;

        var oversizedPrompt = string.Join(" ", Enumerable.Repeat("the kitten is kawaii", 1024));

        await Assert.ThrowsAsync<ArgumentException>(() => embedder.GetEmbeddings(oversizedPrompt, ct));
        Assert.Equal(!keepContextAlive, embedder.Context.NativeHandle.IsClosed);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => embedder.GetEmbeddings(
            "The cat is cute", new CancellationToken(canceled: true)));
        Assert.Equal(!keepContextAlive, embedder.Context.NativeHandle.IsClosed);

        await Assert.ThrowsAsync<ArgumentException>(() => generator.GenerateAsync(["The cat is cute", oversizedPrompt], cancellationToken: ct));
        Assert.Equal(!keepContextAlive, embedder.Context.NativeHandle.IsClosed);

        var recovered = await generator.GenerateAsync(["The cat is cute"], cancellationToken: ct);
        Assert.Single(recovered);
        Assert.DoesNotContain(float.NaN, recovered[0].Vector.ToArray());
    }

    [Fact]
    public async Task GenerateAsyncRejectsMutatedNonePoolingType()
    {
        var ct = TestContext.Current.CancellationToken;
        var @params = new ModelParams(Constants.EmbeddingModelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var embedder = new LLamaEmbedder(weights, @params);
        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;

        @params.PoolingType = LLamaPoolingType.None;
        await Assert.ThrowsAsync<NotSupportedException>(() => generator.GenerateAsync(["The cat is cute"], cancellationToken: ct));
        Assert.True(embedder.Context.NativeHandle.IsClosed);

        @params.PoolingType = LLamaPoolingType.Mean;
        var recovered = await generator.GenerateAsync(["The cat is cute"], cancellationToken: ct);
        Assert.Single(recovered);
    }

    [Fact]
    public async Task MultiChunkNonPooledEmbeddingsMatchSingleChunk()
    {
        var ct = TestContext.Current.CancellationToken;
        const string prompt = "The quick brown fox jumps over the lazy dog";

        var chunkedParams = new ModelParams(Constants.GenerativeModelPath2)
        {
            ContextSize = 32,
            BatchSize = 4,
            UBatchSize = 4,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.None,
        };
        var singleParams = new ModelParams(Constants.GenerativeModelPath2)
        {
            ContextSize = 32,
            BatchSize = 32,
            UBatchSize = 32,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.None,
        };

        using var weights = LLamaWeights.LoadFromFile(chunkedParams);
        using var chunkedEmbedder = new LLamaEmbedder(weights, chunkedParams);
        using var singleEmbedder = new LLamaEmbedder(weights, singleParams);

        var (chunked, chunkedTokens) = await chunkedEmbedder.GetEmbeddingsWithTokenCount(prompt, ct);
        var (single, singleTokens) = await singleEmbedder.GetEmbeddingsWithTokenCount(prompt, ct);

        Assert.True(chunkedTokens > 4);
        Assert.Equal(singleTokens, chunkedTokens);
        Assert.Equal(chunkedTokens, chunked.Count);
        Assert.Equal(singleTokens, single.Count);

        for (var i = 0; i < chunked.Count; i++)
        {
            Assert.DoesNotContain(float.NaN, chunked[i]);
            Assert.True(Dot(chunked[i], single[i]) > 0.99f);
        }
    }
	
	[Fact]
    public async Task MultiChunkLastPoolingEmbeddingsMatchSingleChunk()
    {
        var ct = TestContext.Current.CancellationToken;
        const string prompt = "The quick brown fox jumps over the lazy dog";

        var chunkedParams = new ModelParams(Constants.GenerativeModelPath2)
        {
            ContextSize = 32,
            BatchSize = 4,
            UBatchSize = 4,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Last,
        };
        var singleParams = new ModelParams(Constants.GenerativeModelPath2)
        {
            ContextSize = 32,
            BatchSize = 32,
            UBatchSize = 32,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Last,
        };

        using var weights = LLamaWeights.LoadFromFile(chunkedParams);
        using var chunkedEmbedder = new LLamaEmbedder(weights, chunkedParams);
        using var singleEmbedder = new LLamaEmbedder(weights, singleParams);

        var (chunked, chunkedTokens) = await chunkedEmbedder.GetEmbeddingsWithTokenCount(prompt, ct);
        var (single, singleTokens) = await singleEmbedder.GetEmbeddingsWithTokenCount(prompt, ct);

        Assert.True(chunkedTokens > 4);
        Assert.Equal(singleTokens, chunkedTokens);
        Assert.Single(chunked);
        Assert.Single(single);
        Assert.DoesNotContain(float.NaN, chunked[0]);
        Assert.True(Dot(chunked[0], single[0]) > 0.99f);
    }

    private async Task NonPooledEmbeddings(string modelPath)
    {
        var @params = new ModelParams(modelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.None,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var embedder = new LLamaEmbedder(weights, @params);

        var (kitten, tokenCount) = await embedder.GetEmbeddingsWithTokenCount("the kitten is kawaii");
        Assert.True(tokenCount > 0);
        Assert.Equal(tokenCount, kitten.Count);
        foreach (var embd in kitten)
            Assert.DoesNotContain(float.NaN, embd);

        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;
        await Assert.ThrowsAsync<NotSupportedException>(() => generator.GenerateAsync(["the kitten is kawaii"]));

        var oversizedPrompt = string.Join(" ", Enumerable.Repeat("the kitten is kawaii", 1024));
        await Assert.ThrowsAsync<ArgumentException>(() => embedder.GetEmbeddings(oversizedPrompt));
        Assert.True(embedder.Context.NativeHandle.IsClosed);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => embedder.GetEmbeddings(
            "the kitten is kawaii", new CancellationToken(canceled: true)));
        Assert.True(embedder.Context.NativeHandle.IsClosed);
    }

    [Fact]
    public async Task EmbeddingModelNonPooledEmbeddings()
    {
        await NonPooledEmbeddings(Constants.EmbeddingModelPath);
    }

    [Fact]
    public async Task GenerativeModelNonPooledEmbeddings()
    {
        await NonPooledEmbeddings(Constants.GenerativeModelPath2);
    }
}
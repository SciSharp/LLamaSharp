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

    private async Task CompareEmbeddings(string modelPath)
    {
        var @params = new ModelParams(modelPath)
        {
            ContextSize = 8,
            Threads = 4,
            GpuLayerCount = Constants.CIGpuLayerCount,
            PoolingType = LLamaPoolingType.Mean,
        };
        using var weights = LLamaWeights.LoadFromFile(@params);
        using var embedder = new LLamaEmbedder(weights, @params);

        var cat = (await embedder.GetEmbeddings("The cat is cute")).Single().EuclideanNormalization();
        Assert.DoesNotContain(float.NaN, cat);

        var kitten = (await embedder.GetEmbeddings("The kitten is cute")).Single().EuclideanNormalization();
        Assert.DoesNotContain(float.NaN, kitten);

        var spoon = (await embedder.GetEmbeddings("The spoon is not real")).Single().EuclideanNormalization();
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
        Assert.Null(generator.GetService<LLamaContext>());
        Assert.Null(generator.GetService<string>());

        var embeddings = await generator.GenerateAsync(
        [
            "The cat is cute",
            "The kitten is cute",
            "The spoon is not real"
        ]);
        Assert.NotNull(embeddings.Usage);
        Assert.True(embeddings.Usage.InputTokenCount > 0);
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
        await CompareEmbeddings(Constants.EmbeddingModelPath);
    }

    [Fact]
    public async Task EmbedCompareGenerativeModel()
    {
        await CompareEmbeddings(Constants.GenerativeModelPath2);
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

        var kitten = await embedder.GetEmbeddings("the kitten is kawaii");
        foreach (var embd in kitten)
            Assert.DoesNotContain(float.NaN, embd);

        var generator = (IEmbeddingGenerator<string, Embedding<float>>)embedder;
        await Assert.ThrowsAsync<NotSupportedException>(() => generator.GenerateAsync(["the kitten is kawaii"]));

        var oversizedPrompt = string.Join(" ", Enumerable.Repeat("the kitten is kawaii", 1024));
        await Assert.ThrowsAsync<ArgumentException>(() => embedder.GetEmbeddings(oversizedPrompt));
        Assert.True(embedder.Context.NativeHandle.IsClosed);

        await Assert.ThrowsAsync<OperationCanceledException>(() => embedder.GetEmbeddings(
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
#nullable enable

using LLama.Common;
using LLama.Exceptions;

namespace LLama.Unittest;

public class LoadFromSplitsTests
{
    [Fact]
    public void LoadFromSplits_EmptyPaths_ThrowsArgumentException()
    {
        var parameters = new ModelParams("dummy.gguf");
        Assert.Throws<ArgumentException>(() => LLamaWeights.LoadFromSplits(parameters, Array.Empty<string>()));
    }

    [Fact]
    public async Task LoadFromSplitsAsync_EmptyPaths_ThrowsArgumentException()
    {
        var parameters = new ModelParams("dummy.gguf");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            LLamaWeights.LoadFromSplitsAsync(parameters, Array.Empty<string>(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LoadFromSplits_MissingFile_ThrowsFileNotFoundException()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.gguf");
        var parameters = new ModelParams(missingPath);
        Assert.Throws<FileNotFoundException>(() => LLamaWeights.LoadFromSplits(parameters, new[] { missingPath }));
    }

    [Fact]
    public void LoadFromSplits_InvalidGguf_InvokesNativeAndThrowsLoadWeightsFailedException()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"invalid_{Guid.NewGuid():N}.gguf");
        try
        {
            File.WriteAllBytes(tempFile, new byte[32]);
            var parameters = new ModelParams(tempFile);

            var ex = Assert.Throws<LoadWeightsFailedException>(() =>
                LLamaWeights.LoadFromSplits(parameters, new[] { tempFile }));

#pragma warning disable CS0618
            Assert.Equal(tempFile, ex.ModelPath);
#pragma warning restore CS0618
            Assert.Equal(new[] { tempFile }, ex.ModelPaths);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void LoadWeightsFailedException_MultiplePaths_ExposesModelPaths()
    {
        var paths = new[] { "part1.gguf", "part2.gguf" };
        var ex = new LoadWeightsFailedException(paths);

#pragma warning disable CS0618
        Assert.Equal("part1.gguf", ex.ModelPath);
#pragma warning restore CS0618
        Assert.Equal(paths, ex.ModelPaths);
        Assert.Contains("part1.gguf", ex.Message);
        Assert.Contains("part2.gguf", ex.Message);
    }
}
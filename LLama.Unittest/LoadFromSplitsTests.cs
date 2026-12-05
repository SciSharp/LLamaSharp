#nullable enable

using LLama.Common;
using LLama.Exceptions;
using LLama.Native;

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
        await Assert.ThrowsAsync<ArgumentException>(() => LLamaWeights.LoadFromSplitsAsync(parameters, Array.Empty<string>()));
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

            Assert.Throws<LoadWeightsFailedException>(() =>
                LLamaWeights.LoadFromSplits(parameters, new[] { tempFile }));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}
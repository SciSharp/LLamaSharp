using System.Text;
using LLama.Common;

namespace LLama.Unittest;

public class StreamingTextDecoderTests
    : IDisposable
{
    private readonly LLamaWeights _model;
    private readonly ITestOutputHelper _testOutputHelper;
    private readonly ModelParams _params;

    public StreamingTextDecoderTests(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;
        _params = new ModelParams(Constants.GenerativeModelPath2);
        _model = LLamaWeights.LoadFromFile(_params);
    }

    public void Dispose()
    {
        _model.Dispose();
    }

    [Fact]
    public void DecodesSimpleText()
    {
        var decoder = new StreamingTokenDecoder(Encoding.UTF8, _model);

        const string text = "The cat sat on the mat";
        var tokens = _model.NativeHandle.Tokenize(text, false, false, Encoding.UTF8);

        foreach (var lLamaToken in tokens)
            decoder.Add(lLamaToken);

        Assert.Equal(text, decoder.Read().Trim());
    }

    [Fact]
    public void DecodesComplexText()
    {
        var decoder = new StreamingTokenDecoder(Encoding.UTF8, _model);

        const string text = "猫坐在垫子上 😀🤨🤐😏";
        var tokens = _model.NativeHandle.Tokenize(text, false, false, Encoding.UTF8);

        foreach (var lLamaToken in tokens)
            decoder.Add(lLamaToken);

        Assert.Equal(text, decoder.Read().Trim());
    }

    [Theory]
    [InlineData("<|eot_id|>")]
    [InlineData("<|start_header_id|>")] // Longer than the initial 16 byte buffer
    public void DecodesSpecialTokens(string text)
    {
        // The special tokens in this model are longer than those in the model shared by the other tests
        using var model = LLamaWeights.LoadFromFile(new ModelParams(Constants.GenerativeModelPath) { VocabOnly = true });
        var token = Assert.Single(model.NativeHandle.Tokenize(text, false, true, Encoding.UTF8));

        var decoder = new StreamingTokenDecoder(Encoding.UTF8, model) { DecodeSpecialTokens = true };
        decoder.Add(token);
        Assert.Equal(text, decoder.Read());

        decoder.DecodeSpecialTokens = false;
        decoder.Add(token);
        Assert.Equal("", decoder.Read());
    }
}
using LLama.Batched;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace LLama.Unittest
{
    /// <summary>
    /// Validates the end-to-end integration of the managed speculative decoding engine.
    /// <para>These tests cover Dual-Model speculation, Multi-Token Prediction (MTP) routing, multi-chunk prefill, and BatchedExecutor multiplexing.</para>
    /// </summary>
    public sealed class SpeculativeDecodingTests : IDisposable
    {
        private readonly ITestOutputHelper _testOutputHelper;
        private readonly LLamaWeights _dualModelWeights;
        private readonly ModelParams _targetParams;
        private readonly ModelParams _draftParams;

        public SpeculativeDecodingTests(ITestOutputHelper testOutputHelper)
        {
            _testOutputHelper = testOutputHelper;

            // Use the same lightweight model for target and draft contexts so vocabularies match (49,152)
            // while keeping distinct native target/draft contexts and minimal CI memory usage.
            _targetParams = new ModelParams(Constants.GenerativeModelPath2)
            {
                ContextSize = 1024,
                BatchSize = 512,
                GpuLayerCount = -1,
                MainGpu = 0,
                UBatchSize = 512
            };

            _draftParams = _targetParams with { };
            _dualModelWeights = LLamaWeights.LoadFromFile(_targetParams);
        }

        public void Dispose()
        {
            _dualModelWeights.Dispose();
        }

        /// <summary>
        /// Verifies that standard Dual-Model speculative decoding (Draft-Simple) successfully generates tokens 
        /// through the StatelessExecutor's IAsyncEnumerable streaming pipeline without cache desynchronization.
        /// </summary>
        [Fact]
        public async Task StatelessExecutor_DualModelSpeculation_ProducesOutput()
        {
            var ct = TestContext.Current.CancellationToken;
            var inferenceParams = new InferenceParams { MaxTokens = 10 };

            var executor = new StatelessExecutor(
                weights: _dualModelWeights,
                @params: _targetParams,
                draftWeights: _dualModelWeights,
                draftParams: _draftParams,
                draftTokens: 3,
                useMtp: false
            );

            var tokens = await executor.InferAsync("The quick brown fox", inferenceParams, ct).ToListAsync(ct);

            Assert.NotNull(tokens);
            Assert.True(tokens.Count > 0);
            Assert.True(tokens.Count <= 10);

            var generatedText = string.Join("", tokens);
            _testOutputHelper.WriteLine($"Generated text: {generatedText}");
            Assert.False(string.IsNullOrWhiteSpace(generatedText));
        }

        /// <summary>
        /// Verifies that StatelessExecutor enforces MaxTokens = 0 and MaxTokens = 1 immediately on token #1.
        /// </summary>
        [Fact]
        public async Task StatelessExecutor_DualModelSpeculation_EnforcesMaxTokensOnFirstToken()
        {
            var ct = TestContext.Current.CancellationToken;

            var executor = new StatelessExecutor(
                weights: _dualModelWeights,
                @params: _targetParams,
                draftWeights: _dualModelWeights,
                draftParams: _draftParams,
                draftTokens: 3,
                useMtp: false
            );

            var zeroTokens = await executor.InferAsync("The quick brown fox", new InferenceParams { MaxTokens = 0 }, ct).ToListAsync(ct);
            Assert.Empty(zeroTokens);

            var oneToken = await executor.InferAsync("The quick brown fox", new InferenceParams { MaxTokens = 1 }, ct).ToListAsync(ct);
            Assert.Single(oneToken);
        }

        /// <summary>
        /// Verifies the BatchedExecutor's custom multiplexing logic. 
        /// <para>Specifically tests that a speculative burst is captured in the Conversation's internal queue during the Decode phase, and that Conversation.Sample() dequeues these tokens.</para>
        /// </summary>
        [Fact]
        public async Task BatchedExecutor_DualModelQueue_DequeuesCorrectly()
        {
            var ct = TestContext.Current.CancellationToken;

            using var executor = new BatchedExecutor(
                model: _dualModelWeights,
                contextParams: _targetParams,
                draftModel: _dualModelWeights,
                draftParams: _draftParams,
                draftTokens: 3,
                useMtp: false
            );

            using var conversation = executor.Create();
            var promptTokens = executor.Context.Tokenize("Count to three: 1, 2,");
            conversation.Prompt(promptTokens);

            var sampler = new DefaultSamplingPipeline();

            // 1. Evaluate prompt (Prefill phase - produces 0 speculative tokens)
            var result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);
            Assert.True(conversation.RequiresSampling);
            Assert.False(conversation.HasSpeculativeTokens);

            // Sample the first real token manually
            var token = conversation.Sample(sampler);
            Assert.NotEqual((LLamaToken)0, token);

            // 2. Single token evaluation (Decode phase - this triggers speculative drafting!)
            conversation.Prompt(token);
            result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);

            // NOW we should have captured the burst!
            Assert.True(conversation.HasSpeculativeTokens, "The conversation queue should have captured the speculative burst.");

            int tokenCount = 0;
            while (conversation.HasSpeculativeTokens)
            {
                token = conversation.Sample(sampler);
                Assert.NotEqual((LLamaToken)0, token);

                conversation.Prompt(token);
                tokenCount++;
            }

            Assert.True(tokenCount > 0, "Failed to dequeue any speculative tokens.");
            _testOutputHelper.WriteLine($"Successfully speculatively decoded {tokenCount} tokens in a single batch pass.");
        }

        /// <summary>
        /// Verifies that BatchedExecutor routes 1-token prompt turns to prefill and speculates across multiple concurrent conversations.
        /// </summary>
        [Fact]
        public async Task BatchedExecutor_DualModel_HandlesOneTokenPromptAndConcurrentConversations()
        {
            var ct = TestContext.Current.CancellationToken;

            var concurrentTargetParams = _targetParams with { SeqMax = 4 };
            var concurrentDraftParams = _draftParams with { SeqMax = 4 };

            using var executor = new BatchedExecutor(
                model: _dualModelWeights,
                contextParams: concurrentTargetParams,
                draftModel: _dualModelWeights,
                draftParams: concurrentDraftParams,
                draftTokens: 3,
                useMtp: false
            );

            var sampler = new DefaultSamplingPipeline();

            using var conv1 = executor.Create();
            using var conv2 = executor.Create();

            // 1. Prefill conv1, then send a solo 1-token follow-up prompt via ReadOnlySpan (must route to prefill, not speculation)
            conv1.Prompt(executor.Context.Tokenize("Count to five: 1, 2,"));
            var result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);
            Assert.False(conv1.HasSpeculativeTokens);

            var followUp = executor.Context.Tokenize(" 3", addBos: false);
            conv1.Prompt(followUp.AsSpan(0, 1));
            result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);
            Assert.False(conv1.HasSpeculativeTokens);

            // Sample conv1's first token while its logits are current
            var tok1 = conv1.Sample(sampler);

            // 2. Prefill conv2 and sample its first token
            conv2.Prompt(executor.Context.Tokenize("The alphabet starts with A, B,"));
            result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);
            Assert.False(conv2.HasSpeculativeTokens);

            var tok2 = conv2.Sample(sampler);

            // 3. Concurrent single-token generation for both conversations in one Infer() call
            conv1.Prompt(tok1);
            conv2.Prompt(tok2);

            result = await executor.Infer(ct);
            Assert.Equal(DecodeResult.Ok, result);

            Assert.True(conv1.HasSpeculativeTokens, "Conversation 1 should have captured a speculative burst.");
            Assert.True(conv2.HasSpeculativeTokens, "Conversation 2 should have captured a speculative burst.");
        }

        /// <summary>
        /// Verifies that Multi-Token Prediction (MTP) self-speculation correctly initializes and routes 
        /// the target model's hidden states through its own projection heads, including multi-chunk prompt prefill.
        /// </summary>
        [Fact]
        public async Task StatelessExecutor_Mtp_ProducesOutput()
        {
            var ct = TestContext.Current.CancellationToken;
            var mtpParams = new ModelParams(Constants.MtpModelPath)
            {
                ContextSize = 1024,
                BatchSize = 512,
                LoadMTP = true
            };

            using var mtpWeights = LLamaWeights.LoadFromFile(mtpParams);

            var executor = new StatelessExecutor(
                weights: mtpWeights,
                @params: mtpParams,
                draftTokens: 2,
                useMtp: true
            );

            var tokens = await executor.InferAsync("The quick brown fox", new InferenceParams { MaxTokens = 10 }, ct).ToListAsync(ct);
            Assert.True(tokens.Count > 0);
            Assert.True(tokens.Count <= 10);

            var generatedText = string.Join("", tokens);
            _testOutputHelper.WriteLine($"Generated MTP text: {generatedText}");
            Assert.False(string.IsNullOrWhiteSpace(generatedText));

            // Multi-chunk prompt prefill (prompt tokens > BatchSize) must warm MTP KV cache across all chunks
            var smallBatchParams = mtpParams with
            {
                ContextSize = 512,
                BatchSize = 32,
                UBatchSize = 32,
            };

            var chunkedExecutor = new StatelessExecutor(
                weights: mtpWeights,
                @params: smallBatchParams,
                draftTokens: 2,
                useMtp: true
            );

            string longPrompt = string.Join(" ", Enumerable.Repeat("The quick brown fox jumps over the lazy dog.", 12));
            var chunkedTokens = await chunkedExecutor.InferAsync(longPrompt, new InferenceParams { MaxTokens = 5 }, ct).ToListAsync(ct);
            Assert.True(chunkedTokens.Count > 0);
            Assert.True(chunkedTokens.Count <= 5);
        }
    }
}
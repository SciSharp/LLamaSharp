using System.Text;
using LLama.Common;
using LLama.Exceptions;
using LLama.Native;
using LLama.Sampling;

namespace LLama.Unittest
{
    /// <summary>
    /// A prompt is fed to the model in BatchSize chunks. Prefilling has to evaluate all of them, and none of them may be
    /// lost when the next message is added.
    /// </summary>
    public sealed class PrefillPromptTests
        : IDisposable
    {
        private const uint BatchSize = 16;

        private static readonly string Prompt = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"Shelf {i} holds box number {i * 37}."));

        private readonly LLamaWeights _weights;

        public PrefillPromptTests()
        {
            _weights = LLamaWeights.LoadFromFile(new ModelParams(Constants.GenerativeModelPath2));
        }

        public void Dispose()
        {
            _weights.Dispose();
        }

        private LLamaContext CreateContext(uint contextSize = 512)
        {
            return _weights.CreateContext(new ModelParams(Constants.GenerativeModelPath2)
            {
                ContextSize = contextSize,
                BatchSize = BatchSize,
                GpuLayerCount = Constants.CIGpuLayerCount,
            });
        }

        private static StatefulExecutorBase CreateExecutor(Type type, LLamaContext context)
        {
            return type == typeof(InstructExecutor) ? new InstructExecutor(context) : new InteractiveExecutor(context);
        }

        private static async Task Infer(StatefulExecutorBase executor, string text, int maxTokens)
        {
            var inferenceParams = new InferenceParams { MaxTokens = maxTokens, SamplingPipeline = new GreedySamplingPipeline() };
            await foreach (var _ in executor.InferAsync(text, inferenceParams, TestContext.Current.CancellationToken))
            {
            }
        }

        /// <summary>
        /// Check that every prompt token was given to the model, in order, before the reply was generated
        /// </summary>
        private static void AssertWholePromptWasProcessed(StatefulExecutorBase executor)
        {
            var state = executor.GetStateData();
            Assert.Equal(state.EmbedInps, state.LastTokens.Take(state.EmbedInps.Length));
            Assert.True(state.PastTokensCount >= state.EmbedInps.Length);
        }

        [Theory]
        [InlineData(typeof(InteractiveExecutor))]
        [InlineData(typeof(InstructExecutor))]
        public async Task PrefillPromptAsync_EvaluatesPromptLongerThanBatchSize(Type executorType)
        {
            var promptLength = _weights.Tokenize(Prompt, true, true, Encoding.UTF8).Length;
            Assert.True(promptLength > 3 * BatchSize);

            using var context = CreateContext();
            var executor = CreateExecutor(executorType, context);

            await executor.PrefillPromptAsync(Prompt, TestContext.Current.CancellationToken);
            Assert.Equal(promptLength, executor.GetStateData().PastTokensCount);

            await Infer(executor, "Which box is on shelf 12?", 16);
            AssertWholePromptWasProcessed(executor);
        }

        [Fact]
        public async Task InstructExecutor_KeepsPromptThatWasNotFullyEvaluated()
        {
            using var context = CreateContext();
            var executor = new InstructExecutor(context);

            // With MaxTokens = 0 inference returns after the first chunk of the prompt
            await Infer(executor, Prompt, 0);
            Assert.True(executor.GetStateData().PastTokensCount < executor.GetStateData().EmbedInps.Length);

            await Infer(executor, "Which box is on shelf 12?", 16);
            AssertWholePromptWasProcessed(executor);
        }

        [Theory]
        [InlineData(typeof(InteractiveExecutor))]
        [InlineData(typeof(InstructExecutor))]
        public async Task PrefillPromptAsync_LeavesContextOverflowToInferAsync(Type executorType)
        {
            using var context = CreateContext(contextSize: 256);
            var executor = CreateExecutor(executorType, context);

            var prompt = string.Join("\n", Enumerable.Repeat(Prompt, 4));
            Assert.True(_weights.Tokenize(prompt, true, true, Encoding.UTF8).Length > context.ContextSize);

            await executor.PrefillPromptAsync(prompt, TestContext.Current.CancellationToken);
            Assert.True(executor.GetStateData().PastTokensCount <= context.ContextSize);

            await Assert.ThrowsAsync<ContextOverflowException>(() => Infer(executor, "Which box is on shelf 12?", 16));
        }

        [Theory]
        [InlineData(typeof(InteractiveExecutor))]
        [InlineData(typeof(InstructExecutor))]
        public async Task PrefillPromptAsync_CanBeCancelled(Type executorType)
        {
            using var context = CreateContext();
            var executor = CreateExecutor(executorType, context);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.PrefillPromptAsync(Prompt, new CancellationToken(true)));
        }
    }
}

namespace LLama.Unittest
{
    public sealed class TextTransformTests
    {
        [Fact]
        public void NaiveTextInputTransformTrimsText()
        {
            var transform = new LLamaTransforms.NaiveTextInputTransform();

            Assert.Equal("hello", transform.Transform("hello"));
            Assert.Equal("hello", transform.Transform(" hello"));
            Assert.Equal("hello", transform.Transform("hello "));
            Assert.Equal("hello", transform.Transform(" hello "));
            Assert.Equal("hello world", transform.Transform(" hello world "));
        }

        [Fact]
        public async Task EmptyTextOutputStreamTransformDoesNothing()
        {
            var input = new[] { "Hello", "world" };

            var transform = new LLamaTransforms.EmptyTextOutputStreamTransform();

            Assert.Equal(
                input,
                await transform.TransformAsync(input.ToAsyncEnumerable()).ToArrayAsync(TestContext.Current.CancellationToken)
            );
        }

        // A role-name keyword split over two tokens, with enough text before it that the
        // window had already passed the length limit when its first half arrived
        [Fact]
        public async Task KeywordTransformRemovesKeywordSplitAcrossTokens()
        {
            var input = new[] { "Hello wor", "ld hi", "ghlight", "ed text" };

            var transform = new LLamaTransforms.KeywordTextOutputStreamTransform(["highlight"]);

            var output = await transform.TransformAsync(input.ToAsyncEnumerable()).ToArrayAsync(TestContext.Current.CancellationToken);

            Assert.Equal("Hello world ed text", string.Concat(output));
        }

        // The text left after removing one role name can end in the start of the next one
        [Fact]
        public async Task KeywordTransformRemovesKeywordSplitAfterAnotherMatch()
        {
            var input = new[] { "User: hello Assis", "tant: hi" };

            var transform = new LLamaTransforms.KeywordTextOutputStreamTransform(["User:", "Assistant:"]);

            var output = await transform.TransformAsync(input.ToAsyncEnumerable()).ToArrayAsync(TestContext.Current.CancellationToken);

            Assert.Equal(" hello  hi", string.Concat(output));
        }

        [Fact]
        public async Task KeywordTransformKeepsTextWithoutKeywordsInOrder()
        {
            var input = new[] { "The ", "quick ", "brown ", "fox ", "jumps ", "over ", "the ", "lazy ", "dog" };

            var transform = new LLamaTransforms.KeywordTextOutputStreamTransform(["Assistant:"]);

            var output = await transform.TransformAsync(input.ToAsyncEnumerable()).ToArrayAsync(TestContext.Current.CancellationToken);

            Assert.Equal(string.Concat(input), string.Concat(output));
        }

        [Fact]
        public async Task KeywordTransformDropsTokensOfSplitKeywordWhenRemovingAllMatchedTokens()
        {
            var input = new[] { "Sure, here is the answer. Assis", "tant:", " 42" };

            var transform = new LLamaTransforms.KeywordTextOutputStreamTransform(["Assistant:"], removeAllMatchedTokens: true);

            var output = await transform.TransformAsync(input.ToAsyncEnumerable()).ToArrayAsync(TestContext.Current.CancellationToken);

            Assert.Equal(" 42", string.Concat(output));
        }
    }
}

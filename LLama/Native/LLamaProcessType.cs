namespace LLama.Native
{
    /// <summary>
    /// Processing mode passed to <see cref="SafeLLamaContextHandle.Process"/>.
    /// </summary>
    public enum LLamaProcessType : int
    {
        /// <summary>
        /// Process the extended batch using the encoder graph.
        /// </summary>
        Encode = 0,

        /// <summary>
        /// Process the extended batch using the decoder graph.
        /// </summary>
        Decode = 1,
    }
}
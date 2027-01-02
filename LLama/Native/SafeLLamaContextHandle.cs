using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using LLama.Exceptions;

namespace LLama.Native
{
    /// <summary>
    /// A safe wrapper around a llama_context
    /// </summary>
    // ReSharper disable once ClassNeverInstantiated.Global (used implicitly in native API)
    public sealed class SafeLLamaContextHandle
        : SafeLLamaHandleBase
    {
        #region properties and fields
        /// <summary>
        /// Total number of tokens in the context
        /// </summary>
        public uint ContextSize => llama_n_ctx(this);

        /// <summary>
        /// Dimension of embedding vectors
        /// </summary>
        public int EmbeddingSize => ThrowIfDisposed().EmbeddingSize;

        /// <summary>
        /// Get the maximum batch size for this context
        /// </summary>
        public uint BatchSize => llama_n_batch(this);

        /// <summary>
        /// Get the physical maximum batch size for this context
        /// </summary>
        public uint UBatchSize => llama_n_ubatch(this);
        
        /// <summary>
        /// Get the number of maximum sequences allowed
        /// </summary>
        public uint MaxSeq => llama_n_seq_max(this);

        /// <summary>
        /// Get the number of recurrent-state snapshots per seq for rollback
        /// </summary>
        public uint RecurrentRollbackSnapshots => llama_n_rs_seq(this);

        /// <summary>
        /// Returns true if this context is paired with another context via <c>ctx_other</c> (e.g., an MTP draft context paired to its target context)
        /// </summary>
        public bool HasPairedContext => llama_get_ctx_other(this) != IntPtr.Zero;

        /// <summary>
        /// Returns true if this context accepts extended batch entries added with <see cref="SafeLLamaBatchExtHandle.AddEmbeddingRow"/>
        /// </summary>
        public bool SupportsEmbeddingRow => llama_supports_embd_row(this);

        /// <summary>
        /// Get or set the number of threads used for generation of a single token.
        /// </summary>
        public int GenerationThreads
        {
            get => llama_n_threads(this);
            set => llama_set_n_threads(this, value, BatchThreads);
        }

        /// <summary>
        /// Get or set the number of threads used for prompt and batch processing (multiple token).
        /// </summary>
        public int BatchThreads
        {
            get => llama_n_threads_batch(this);
            set => llama_set_n_threads(this, GenerationThreads, value);
        }

        /// <summary>
        /// Get or set whether this context uses causal attention
        /// </summary>
        public bool CausalAttention
        {
            get => llama_get_causal_attn(this);
            set => llama_set_causal_attn(this, value);
        }

        /// <summary>
        /// Get the pooling type for this context
        /// </summary>
        public LLamaPoolingType PoolingType => llama_pooling_type(this);

        /// <summary>
        /// Get the model which this context is using
        /// </summary>
        public SafeLlamaModelHandle ModelHandle => ThrowIfDisposed();

        /// <summary>
        /// Get the vocabulary for the model this context is using
        /// </summary>
        public SafeLlamaModelHandle.Vocabulary Vocab => ThrowIfDisposed().Vocab;

        private SafeLlamaModelHandle? _model;
        #endregion

        #region construction/destruction
        /// <inheritdoc />
        protected override bool ReleaseHandle()
        {
            llama_free(handle);
            SetHandle(IntPtr.Zero);

            // Decrement refcount on model
            _model?.DangerousRelease();
            _model = null!;

            return true;
        }

        private SafeLlamaModelHandle ThrowIfDisposed()
        {
            if (IsClosed)
                throw new ObjectDisposedException("Cannot use this `SafeLLamaContextHandle` - it has been disposed");
            if (_model == null || _model.IsClosed)
                throw new ObjectDisposedException("Cannot use this `SafeLLamaContextHandle` - `SafeLlamaModelHandle` has been disposed");

            return _model!;
        }

        /// <summary>
        /// Create a new llama_state for the given model
        /// </summary>
        /// <param name="model"></param>
        /// <param name="lparams"></param>
        /// <returns></returns>
        /// <exception cref="RuntimeError"></exception>
        public static SafeLLamaContextHandle Create(SafeLlamaModelHandle model, LLamaContextParams lparams)
        {
            var ctx = llama_init_from_model(model, lparams);
            if (ctx == null || ctx.IsInvalid)
                throw new RuntimeError("Failed to create context from model");

            // Increment the model reference count while this context exists.
            // DangerousAddRef throws if it fails, so there is no need to check "success"
            ctx._model = model;
            var success = false;
            ctx._model.DangerousAddRef(ref success);

            return ctx;
        }
        #endregion

        #region Native API
        static SafeLLamaContextHandle()
        {
            // This ensures that `NativeApi` has been loaded before calling the two native methods below
            NativeApi.llama_empty_call();
        }

        /// <summary>
        /// Create a new llama_context with the given model. **This should never be called directly! Always use SafeLLamaContextHandle.Create**!
        /// </summary>
        /// <param name="model"></param>
        /// <param name="params"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern SafeLLamaContextHandle llama_init_from_model(SafeLlamaModelHandle model, LLamaContextParams @params);

        /// <summary>
        /// Frees all allocated memory in the given llama_context
        /// </summary>
        /// <param name="ctx"></param>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_free(IntPtr ctx);

        /// <summary>
        /// Set a callback which can abort computation
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="abort_callback"></param>
        /// <param name="abort_callback_data"></param>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        // ReSharper disable InconsistentNaming
        private static extern unsafe void llama_set_abort_callback(SafeLLamaContextHandle ctx, GgmlAbortCallback abort_callback, void* abort_callback_data);
        // ReSharper restore InconsistentNaming

        /// <summary>
        /// If this returns true computation is cancelled
        /// </summary>
        /// <param name="data"></param>
        /// <returns></returns>
        private unsafe delegate bool GgmlAbortCallback(void* data);

        /// <summary>
        /// Process a batch of tokens.
        /// Requires the context to have a memory.
        /// For encode-decoder contexts, processes the batch using the decoder.
        /// Positive return values does not mean a fatal error, but rather a warning.
        /// Upon fatal-error or abort, the ubatches that managed to be been processed will remain in the memory state of the context
        ///   To handle this correctly, query the memory state using llama_memory_seq_pos_min() and llama_memory_seq_pos_max()
        /// Upon other return values, the memory state is restored to the state before this call
        ///    0 - success
        ///    1 - could not find a memory slot for the batch (try reducing the size of the batch or increase the context)
        ///    2 - aborted     (processed ubatches will remain in the context's memory)
        ///   -1 - invalid input batch
        /// &lt; -1 - fatal error (processed ubatches will remain in the context's memory)
        /// </summary>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_decode(SafeLLamaContextHandle ctx, LLamaNativeBatch batch);

        /// <summary>
        /// Process a batch of tokens.
        /// In contrast to llama_decode() - this call does not use KV cache.
        /// For encode-decoder contexts, processes the batch using the encoder.
        /// Can store the encoder output internally for later use by the decoder's cross-attention layers.
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="batch"></param>
        /// <returns>0 = success <br />&lt; 0 = error</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_encode(SafeLLamaContextHandle ctx, LLamaNativeBatch batch);

        /// <summary>
        /// Set the number of threads used for decoding
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="n_threads">n_threads is the number of threads used for generation (single token)</param>
        /// <param name="n_threads_batch">n_threads_batch is the number of threads used for prompt and batch processing (multiple tokens)</param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        // ReSharper disable InconsistentNaming
        private static extern void llama_set_n_threads(SafeLLamaContextHandle ctx, int n_threads, int n_threads_batch);
        // ReSharper restore InconsistentNaming

        /// <summary>
        /// Get the number of threads used for generation of a single token.
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_n_threads(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Get the number of threads used for prompt and batch processing (multiple token).
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_n_threads_batch(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Token logits obtained from the last call to llama_decode
        /// The logits for the last token are stored in the last row
        /// Can be mutated in order to change the probabilities of the next token.<br />
        /// Rows: n_tokens<br />
        /// Cols: n_vocab
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_logits(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Logits for the ith token. Equivalent to: llama_get_logits(ctx) + i*n_vocab
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="i"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_logits_ith(SafeLLamaContextHandle ctx, int i);

        /// <summary>
        /// Get the size of the context window for the model for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint llama_n_ctx(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Get the batch size for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint llama_n_batch(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Get the ubatch size for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint llama_n_ubatch(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Returns the **actual** size in bytes of the state (logits, embedding and memory).
        /// Only use when saving the state, not when restoring it, otherwise the size may be too small.
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern nuint llama_state_get_size(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Copies the state to the specified destination address.
        /// Destination needs to have allocated enough memory.
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="dest"></param>
        /// <param name="size"></param>
        /// <returns>the number of bytes copied</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe nuint llama_state_get_data(SafeLLamaContextHandle ctx, byte* dest, nuint size);

        /// <summary>
        /// Set the state reading from the specified address
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="src"></param>
        /// <param name="size"></param>
        /// <returns>the number of bytes read</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe nuint llama_state_set_data(SafeLLamaContextHandle ctx, byte* src, nuint size);

        /// <summary>
        /// Get the exact size needed to copy the state of a single sequence
        /// </summary>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern nuint llama_state_seq_get_size(SafeLLamaContextHandle ctx, LLamaSeqId seqId);

        /// <summary>
        /// Copy the state of a single sequence into the specified buffer
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="dst"></param>
        /// <param name="size"></param>
        /// <param name="seqId"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe nuint llama_state_seq_get_data(SafeLLamaContextHandle ctx, byte* dst, nuint size, LLamaSeqId seqId);

        /// <summary>
        /// Copy the sequence data (originally copied with `llama_state_seq_get_data`) into the specified sequence
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="src"></param>
        /// <param name="size"></param>
        /// <param name="destSeqId"></param>
        /// <returns>
        ///  - Positive: Ok
        ///  - Zero: Failed to load
        /// </returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe nuint llama_state_seq_set_data(SafeLLamaContextHandle ctx, byte* src, nuint size, LLamaSeqId destSeqId);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern LLamaPerfContextTimings llama_perf_context(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_perf_context_print(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_perf_context_reset(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Wait until all computations are finished. This is automatically done when using any of the functions to obtain computation results
        /// and is not necessary to call it explicitly in most cases.
        /// </summary>
        /// <param name="ctx"></param>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_synchronize(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int llama_set_adapters_lora(SafeLLamaContextHandle context, IntPtr* adapters, nuint nAdapters, float* scales);

        /// <summary>
        /// Get metadata value as a string by key name
        /// </summary>
        /// <param name="adapter"></param>
        /// <param name="key"></param>
        /// <param name="buf"></param>
        /// <param name="buf_size"></param>
        /// <returns>The length of the value string (on success) -1 otherwise </returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        // ReSharper disable once InconsistentNaming
        private static extern int llama_adapter_meta_val_str(IntPtr adapter, string key, StringBuilder buf, UIntPtr buf_size);
        
        /// <summary>
        /// Get the number of metadata key value pairs
        /// </summary>
        /// <param name="adapter"></param>
        /// <returns>The count of meta key value pairs</returns>
        [DllImport(NativeApi.libraryName, CallingConvention =  CallingConvention.Cdecl)]
        private static extern int llama_adapter_meta_count(IntPtr adapter);
        
        /// <summary>
        /// Get metadata key name by index
        /// </summary>
        /// <param name="adapter"></param>
        /// <param name="i"></param>
        /// <param name="buf"></param>
        /// <param name="buf_size"></param>
        /// <returns>The length of string i.e meta key (on success) -1 otherwise</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        // ReSharper disable once InconsistentNaming
        private static extern int llama_adapter_meta_key_by_index(IntPtr adapter, int i, StringBuilder buf, UIntPtr buf_size);
        
        /// <summary>
        /// Get metadata key value by index
        /// </summary>
        /// <param name="adapter"></param>
        /// <param name="i"></param>
        /// <param name="buf"></param>
        /// <param name="buf_size"></param>
        /// <returns>The length of value string (on success) -1 otherwise</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        // ReSharper disable once InconsistentNaming
        private static extern int llama_adapter_meta_val_by_index(IntPtr adapter, int i, StringBuilder buf,  UIntPtr buf_size);

        /// <summary>
        /// Get the pooling type for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern LLamaPoolingType llama_pooling_type(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Get the embeddings for a sequence id.
        /// Returns NULL if pooling_type is LLAMA_POOLING_TYPE_NONE
        /// when pooling_type == LLAMA_POOLING_TYPE_RANK, returns float[n_cls_out] with the rank(s) of the sequence
        /// otherwise: float[n_embd] (1-dimensional)
        /// </summary>
        /// <returns>A pointer to the first float in an embedding, length = ctx.EmbeddingSize</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_embeddings_seq(SafeLLamaContextHandle ctx, LLamaSeqId id);

        /// <summary>
        /// Get the embeddings for the ith sequence.
        /// Equivalent to: llama_get_embeddings(ctx) + ctx->output_ids[i]*n_embd
        /// </summary>
        /// <returns>A pointer to the first float in an embedding, length = ctx.EmbeddingSize</returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_embeddings_ith(SafeLLamaContextHandle ctx, int i);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr llama_get_memory(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Set whether to use causal attention or not. If set to true, the model will only attend to the past tokens
        /// </summary>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_causal_attn(SafeLLamaContextHandle ctx, [MarshalAs(UnmanagedType.U1)] bool causalAttn);

        /// <summary>
        /// Returns whether the context is currently using causal attention
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_get_causal_attn(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Set whether the context outputs embeddings or not
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="embeddings">If true, embeddings will be returned but logits will not</param>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_embeddings(SafeLLamaContextHandle ctx, [MarshalAs(UnmanagedType.U1)] bool embeddings);

        /// <summary>
        /// Get the n_seq_max for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint llama_n_seq_max(SafeLLamaContextHandle ctx);

        /// <summary>
        /// Get the n_rs_seq for this context
        /// </summary>
        /// <param name="ctx"></param>
        /// <returns></returns>
        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint llama_n_rs_seq(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr llama_get_ctx_other(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_embeddings_nextn(
            SafeLLamaContextHandle ctx,
            [MarshalAs(UnmanagedType.U1)] bool value,
            [MarshalAs(UnmanagedType.U1)] bool masked);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_nextn_layer_offset(SafeLLamaContextHandle ctx, int offset);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_embeddings_nextn(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_embeddings_nextn_ith(SafeLLamaContextHandle ctx, int i);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_embeddings_layer_inp(
            SafeLLamaContextHandle ctx,
            uint lid,
            [MarshalAs(UnmanagedType.U1)] bool value);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float* llama_get_embeddings_layer_inp(SafeLLamaContextHandle ctx, uint lid);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_set_embeddings_layer_inp_dev(
            SafeLLamaContextHandle ctx,
            [MarshalAs(UnmanagedType.U1)] bool value);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_supports_embd_row(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_set_embeddings_nextn_dev(
            SafeLLamaContextHandle ctx,
            [MarshalAs(UnmanagedType.U1)] bool value);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern unsafe bool llama_get_embeddings_nextn_rows(
            SafeLLamaContextHandle ctx,
            long row0,
            long n_rows,
            float* @out);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern unsafe bool llama_set_embeddings_nextn_rows(
            SafeLLamaContextHandle ctx,
            long row0,
            long n_rows,
            float* data);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_set_ctx_state_src(SafeLLamaContextHandle ctx, SafeLLamaContextHandle ctx_src);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "llama_set_ctx_state_src")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_set_ctx_state_src_raw(SafeLLamaContextHandle ctx, IntPtr ctx_src);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_process(SafeLLamaContextHandle ctx, LLamaProcessType type, SafeLLamaBatchExtHandle batch);
        #endregion

        #region Setters
        /// <summary>
        /// Set whether to use causal attention or not. If set to true, the model will only attend to the past tokens
        /// </summary>
        [Obsolete("Use `CausalAttention` property instead")]
        public void SetCausalAttention(bool value)
        {
            llama_set_causal_attn(this, value);
        }

        /// <summary>
        /// Set whether the context outputs embeddings or not
        /// </summary>
        /// <param name="value">If true, embeddings will be returned but logits will not</param>
        public void SetEmbeddings(bool value)
        {
            llama_set_embeddings(this, value);
        }
        #endregion

        #region LoRA
        /// <summary>
        /// Set the LoRa adapters on the context
        /// </summary>
        /// <param name="adapters"></param>
        /// <exception cref="ArgumentException"></exception>
        public void SetLoraAdapters(params Span<(LoraAdapter Adapter, float Scale)> adapters)
        {
            // Check adapters are all valid and attached to this model
            foreach (var adapter in adapters)
            {
                if (adapter.Adapter.Model != ModelHandle)
                    throw new ArgumentException("Cannot add LoRA adapter which was loaded for a different model");
                if (!adapter.Adapter.Loaded)
                    throw new ArgumentException("Cannot add LoRA adapter which has been unloaded");
            }

            // Copy data into buffers
            Span<IntPtr> adapterPtrs = stackalloc IntPtr[adapters.Length];
            Span<float> scales = stackalloc float[adapters.Length];
            for (var i = 0; i < adapters.Length; i++)
            {
                adapterPtrs[i] = adapters[i].Adapter.Pointer;
                scales[i] = adapters[i].Scale;
            }

            // Set adapters
            unsafe
            {
                fixed (IntPtr* adapterPtrsPtr = adapterPtrs)
                fixed (float* scalesPtr = scales)
                {
                    llama_set_adapters_lora(
                        this,
                        adapterPtrsPtr,
                        (nuint)adapters.Length,
                        scalesPtr
                    );
                }
            }
        }
        #endregion

        #region GetLogits
        /// <summary>
        /// Token logits obtained from the last call to llama_decode.
        /// The logits for the last token are stored in the last row.
        /// Only tokens with `logits = true` requested are present.<br/>
        /// Can be mutated in order to change the probabilities of the next token.<br />
        /// Rows: n_tokens<br />
        /// Cols: n_vocab
        /// </summary>
        /// <param name="numTokens">
        /// The amount of tokens whose logits should be retrieved, in <b>[numTokens X n_vocab]</b> format.<br/>
        /// Tokens' order is based on their order in the LlamaBatch (so, first tokens are first, etc).<br/>
        /// This is helpful when requesting logits for many tokens in a sequence, or want to decode multiple sequences in one go.
        /// </param>
        /// <returns></returns>
        public Span<float> GetLogits(int numTokens = 1)
        {
            var model = ThrowIfDisposed();

            unsafe
            {
                var logits = llama_get_logits(this);
                return new Span<float>(logits, model.Vocab.Count * numTokens);
            }
        }

        /// <summary>
        /// Logits for the ith token. Equivalent to: llama_get_logits(ctx) + i*n_vocab
        /// </summary>
        /// <param name="i"></param>
        /// <returns></returns>
        public Span<float> GetLogitsIth(int i)
        {
            var model = ThrowIfDisposed();

            unsafe
            {
                var logits = llama_get_logits_ith(this, i);
                if (logits == null)
                    throw new GetLogitsInvalidIndexException(i);

                return new Span<float>(logits, model.Vocab.Count);
            }
        }
        #endregion

        #region GetEmbeddings()
        /// <summary>
        /// Get the embeddings for the ith sequence.
        /// Equivalent to: llama_get_embeddings(ctx) + ctx->output_ids[i]*n_embd
        /// </summary>
        /// <returns>A pointer to the first float in an embedding, length = ctx.EmbeddingSize</returns>
        public Span<float> GetEmbeddingsIth(LLamaPos pos)
        {
            var model = ThrowIfDisposed();

            unsafe
            {
                var embd = llama_get_embeddings_ith(this, pos.Value);
                Debug.Assert(embd != null);
                return new Span<float>(embd, model.EmbeddingSize);
            }
        }

        /// <summary>
        /// Get the embeddings for the a specific sequence.
        /// Equivalent to: llama_get_embeddings(ctx) + ctx->output_ids[i]*n_embd
        /// </summary>
        /// <returns>A pointer to the first float in an embedding, length = ctx.EmbeddingSize</returns>
        public Span<float> GetEmbeddingsSeq(LLamaSeqId seq)
        {
            var model = ThrowIfDisposed();

            unsafe
            {
                var embd = llama_get_embeddings_seq(this, seq);
                Debug.Assert(embd != null);
                return new Span<float>(embd, model.EmbeddingSize);
            }
        }
        #endregion

        #region NextN / Speculative Decoding
        /// <summary>
        /// Enables or disables NextN hidden-state embedding extraction for this context.
        /// </summary>
        /// <param name="value"><c>true</c> to capture NextN hidden states during decode.</param>
        /// <param name="masked">If <c>true</c>, only tokens with output logits requested are captured; if <c>false</c>, all batch tokens are captured.</param>
        public void SetEmbeddingsNextn(bool value, bool masked = false)
        {
            ThrowIfDisposed();
            llama_set_embeddings_nextn(this, value, masked);
        }

        /// <summary>
        /// Selects which appended NextN head the <c>DECODER_MTP</c> graph executes (<c>il = n_layer + offset</c>). Default is 0.
        /// </summary>
        /// <param name="offset">Zero-based offset of the NextN layer to run.</param>
        public void SetNextnLayerOffset(int offset)
        {
            ThrowIfDisposed();
            llama_set_nextn_layer_offset(this, offset);
        }

        /// <summary>
        /// Gets a span over host-resident NextN embeddings produced by the last decode call, or an empty span if unavailable.
        /// </summary>
        /// <param name="numTokens">Number of token rows to expose.</param>
        public Span<float> GetEmbeddingsNextn(int numTokens = 1)
        {
            var model = ThrowIfDisposed();
            if (numTokens < 0)
                throw new ArgumentOutOfRangeException(nameof(numTokens), "Token count must be non-negative.");
            if (numTokens == 0)
                return Span<float>.Empty;

            unsafe
            {
                var embd = llama_get_embeddings_nextn(this);
                return embd == null ? Span<float>.Empty : new Span<float>(embd, checked(model.NextnEmbeddingSize * numTokens));
            }
        }

        /// <summary>
        /// Gets a span over the NextN embedding row for the <paramref name="i"/>-th token of the last decode call, or an empty span if unavailable.
        /// </summary>
        /// <param name="i">Token index (negative values index from the end, e.g., <c>-1</c> is the last token).</param>
        public Span<float> GetEmbeddingsNextnIth(int i)
        {
            var model = ThrowIfDisposed();

            unsafe
            {
                var embd = llama_get_embeddings_nextn_ith(this, i);
                return embd == null ? Span<float>.Empty : new Span<float>(embd, model.NextnEmbeddingSize);
            }
        }

        /// <summary>
        /// Enables or disables extraction of the input embeddings of layer <paramref name="layerId"/>.
        /// </summary>
        /// <param name="layerId">Zero-based layer index.</param>
        /// <param name="value"><c>true</c> to enable extraction; <c>false</c> to disable.</param>
        public void SetEmbeddingsLayerInput(uint layerId, bool value)
        {
            ThrowIfDisposed();
            llama_set_embeddings_layer_inp(this, layerId, value);
        }

        /// <summary>
        /// Gets a span over the extracted input embeddings of layer <paramref name="layerId"/>, or an empty span if unavailable.
        /// </summary>
        /// <param name="layerId">Zero-based layer index.</param>
        /// <param name="numTokens">Number of token rows to expose.</param>
        public Span<float> GetEmbeddingsLayerInput(uint layerId, int numTokens = 1)
        {
            var model = ThrowIfDisposed();
            if (numTokens < 0)
                throw new ArgumentOutOfRangeException(nameof(numTokens), "Token count must be non-negative.");
            if (numTokens == 0)
                return Span<float>.Empty;

            unsafe
            {
                var embd = llama_get_embeddings_layer_inp(this, layerId);
                return embd == null ? Span<float>.Empty : new Span<float>(embd, checked(model.EmbeddingSize * numTokens));
            }
        }

        /// <summary>
        /// Configures whether enabled layer inputs are written to a device buffer instead of host memory.
        /// </summary>
        /// <param name="value"><c>true</c> to use a device buffer.</param>
        public void SetEmbeddingsLayerInputDevice(bool value)
        {
            ThrowIfDisposed();
            llama_set_embeddings_layer_inp_dev(this, value);
        }

        /// <summary>
        /// Configures whether unmasked <c>h_nextn</c> rows are written to a device buffer instead of host memory.
        /// </summary>
        /// <param name="value"><c>true</c> to enable device-resident NextN rows.</param>
        /// <returns><c>true</c> if the device buffer is active; <c>false</c> if rows will fall back to host memory.</returns>
        public bool SetEmbeddingsNextnDevice(bool value)
        {
            ThrowIfDisposed();
            return llama_set_embeddings_nextn_dev(this, value);
        }

        /// <summary>
        /// Copies rows from the <c>h_nextn</c> device buffer into <paramref name="destination"/>.
        /// </summary>
        /// <param name="row0">Starting row index in the device buffer.</param>
        /// <param name="nRows">Number of rows to copy.</param>
        /// <param name="destination">Destination host span (must hold at least <c>nRows * ModelHandle.NextnEmbeddingSize</c> floats).</param>
        /// <returns><c>true</c> on success.</returns>
        public bool GetEmbeddingsNextnRows(long row0, long nRows, Span<float> destination)
        {
            var model = ThrowIfDisposed();
            if (nRows < 0)
                throw new ArgumentOutOfRangeException(nameof(nRows), "Row count must be non-negative.");
            if (nRows == 0)
                return true;

            var required = checked(nRows * model.NextnEmbeddingSize);
            if (destination.Length < required)
                throw new ArgumentException($"Destination span is too small ({destination.Length} < {required}).", nameof(destination));

            unsafe
            {
                fixed (float* ptr = destination)
                    return llama_get_embeddings_nextn_rows(this, row0, nRows, ptr);
            }
        }

        /// <summary>
        /// Copies rows from <paramref name="data"/> into the <c>h_nextn</c> device buffer (e.g., scratch rows at <c>n_batch + seq_id</c>).
        /// </summary>
        /// <param name="row0">Starting row index in the device buffer.</param>
        /// <param name="nRows">Number of rows to copy.</param>
        /// <param name="data">Source host span (must hold at least <c>nRows * ModelHandle.NextnEmbeddingSize</c> floats).</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetEmbeddingsNextnRows(long row0, long nRows, ReadOnlySpan<float> data)
        {
            var model = ThrowIfDisposed();
            if (nRows < 0)
                throw new ArgumentOutOfRangeException(nameof(nRows), "Row count must be non-negative.");
            if (nRows == 0)
                return true;

            var required = checked(nRows * model.NextnEmbeddingSize);
            if (data.Length < required)
                throw new ArgumentException($"Source span is too small ({data.Length} < {required}).", nameof(data));

            unsafe
            {
                fixed (float* ptr = data)
                    return llama_set_embeddings_nextn_rows(this, row0, nRows, ptr);
            }
        }

        /// <summary>
        /// Binds this context to read device state rows (<see cref="SafeLLamaBatchExtHandle.SetStateEmbeddingRow"/>) directly from the <c>h_nextn</c> device buffer of <paramref name="sourceContext"/>.
        /// </summary>
        /// <param name="sourceContext">Source context, or <c>null</c> to unbind.</param>
        /// <returns><c>true</c> if this context can decode batches using device state rows.</returns>
        public bool SetStateSourceContext(SafeLLamaContextHandle? sourceContext)
        {
            ThrowIfDisposed();
            if (sourceContext is null)
                return llama_set_ctx_state_src_raw(this, IntPtr.Zero);

            if (sourceContext.IsInvalid || sourceContext.IsClosed)
                throw new ObjectDisposedException(nameof(sourceContext), "Source context handle must be valid and open.");

            return llama_set_ctx_state_src(this, sourceContext);
        }
        #endregion

        #region tokens
        /// <summary>
        /// Convert the given text into tokens
        /// </summary>
        /// <param name="text">The text to tokenize</param>
        /// <param name="add_bos">Whether the "BOS" token should be added</param>
        /// <param name="encoding">Encoding to use for the text</param>
        /// <param name="special">Allow tokenizing special and/or control tokens which otherwise are not exposed and treated as plaintext.</param>
        /// <returns></returns>
        /// <exception cref="RuntimeError"></exception>
        // ReSharper disable once InconsistentNaming
        public LLamaToken[] Tokenize(string text, bool add_bos, bool special, Encoding encoding)
        {
            return ThrowIfDisposed().Tokenize(text, add_bos, special, encoding);
        }

        /// <summary>
        /// Convert a single llama token into bytes
        /// </summary>
        /// <param name="token">Token to decode</param>
        /// <param name="dest">A span to attempt to write into. If this is too small nothing will be written</param>
        /// <returns>The size of this token. **nothing will be written** if this is larger than `dest`</returns>
        public uint TokenToSpan(LLamaToken token, Span<byte> dest)
        {
            return ThrowIfDisposed().TokenToSpan(token, dest);
        }
        #endregion

        #region infer
        /// <summary>
        /// This object exists to ensure there is only ever 1 inference running at a time. This is a workaround for thread safety issues in llama.cpp itself.
        /// Most notably CUDA, which seems to use some global singleton resources and will crash if multiple inferences are run (even against different models).
        /// 
        /// For more information see these issues:
        ///  - https://github.com/SciSharp/LLamaSharp/issues/596
        ///  - https://github.com/ggerganov/llama.cpp/issues/3960
        ///
        /// If these are ever resolved this lock can probably be removed.
        /// </summary>
        private static readonly object GlobalInferenceLock = new();

        /// <summary>
        /// Wait until all computations are finished. This is automatically done when using any of the functions to obtain computation results
        /// and is not necessary to call it explicitly in most cases.
        /// </summary>
        public void Synchronize()
        {
            lock (GlobalInferenceLock)
                llama_synchronize(this);
        }

        /// <summary>
        /// Processes a batch of tokens with the encoder part of the encoder-decoder model. Stores the encoder output
        /// internally for later use by the decoder cross-attention layers.
        /// </summary>
        /// <param name="batch"></param>
        /// <returns>0 = success <br />&lt; 0 = error (the memory state is restored to the state before this call)</returns>
        public DecodeResult Encode(LLamaBatch batch)
        {
            if (batch.TokenCount == 0)
                return DecodeResult.Ok;

            lock (GlobalInferenceLock)
                using (batch.ToNativeBatch(out var nb))
                    return (DecodeResult)llama_encode(this, nb);
        }

        /// <summary>
        /// Process a batch of tokens.
        /// Requires the context to have a memory.
        /// For encode-decoder contexts, processes the batch using the decoder.
        /// Positive return values does not mean a fatal error, but rather a warning.
        /// Upon fatal-error or abort, the ubatches that managed to be been processed will remain in the memory state of the context
        ///   To handle this correctly, query the memory state using llama_memory_seq_pos_min() and llama_memory_seq_pos_max()
        /// Upon other return values, the memory state is restored to the state before this call
        ///    0 - success
        ///    1 - could not find a memory slot for the batch (try reducing the size of the batch or increase the context)
        ///    2 - aborted     (processed ubatches will remain in the context's memory)
        ///   -1 - invalid input batch
        /// &lt; -1 - fatal error (processed ubatches will remain in the context's memory)
        /// </summary>
        public DecodeResult Decode(LLamaBatch batch)
        {
            if (batch.TokenCount == 0)
                return DecodeResult.Ok;

            lock (GlobalInferenceLock)
                using (batch.ToNativeBatch(out var nb))
                    return (DecodeResult)llama_decode(this, nb);
        }

        /// <summary>
        /// Decode a set of tokens in batch-size chunks.
        /// </summary>
        /// <param name="tokens"></param>
        /// <param name="id"></param>
        /// <param name="batch"></param>
        /// <param name="n_past"></param>
        /// <returns>A tuple, containing the decode result and the number of tokens that have <b>not</b> been decoded yet.</returns>
        // ReSharper disable once InconsistentNaming
        internal (DecodeResult, int) Decode(List<LLamaToken> tokens, LLamaSeqId id, LLamaBatch batch, ref int n_past)
        {
            if (tokens.Count == 0)
                return (DecodeResult.Ok, 0);

            var batchSize = checked((int)BatchSize);

            // Evaluate the prompt, in chunks smaller than the max batch size
            // ReSharper disable once InconsistentNaming
            var n_left = tokens.Count;
            for (var i = 0; i < tokens.Count; i += batchSize)
            {
                // ReSharper disable once InconsistentNaming
                var n_eval = tokens.Count - i;
                if (n_eval > batchSize)
                    n_eval = batchSize;

                batch.Clear();
                for (var j = 0; j < n_eval; j++)
                    batch.Add(tokens[i + j], n_past++, id, (i + j) == tokens.Count - 1);

                var returnCode = Decode(batch);
                if (returnCode != DecodeResult.Ok)
                    return (returnCode, n_left);

                n_left -= n_eval;
            }

            return (DecodeResult.Ok, 0);
        }

        /// <summary>
        /// Process a batch of tokens.
        /// Requires the context to have a memory.
        /// For encode-decoder contexts, processes the batch using the decoder.
        /// Positive return values does not mean a fatal error, but rather a warning.
        /// Upon fatal-error or abort, the ubatches that managed to be been processed will remain in the memory state of the context
        ///   To handle this correctly, query the memory state using llama_memory_seq_pos_min() and llama_memory_seq_pos_max()
        /// Upon other return values, the memory state is restored to the state before this call
        ///    0 - success
        ///    1 - could not find a memory slot for the batch (try reducing the size of the batch or increase the context)
        ///    2 - aborted     (processed ubatches will remain in the context's memory)
        ///   -1 - invalid input batch
        /// &lt; -1 - fatal error (processed ubatches will remain in the context's memory)
        /// </summary>
        public DecodeResult Decode(LLamaBatchEmbeddings batch)
        {
            if (batch.EmbeddingsCount == 0)
                return DecodeResult.Ok;

            lock (GlobalInferenceLock)
                using (batch.ToNativeBatch(out var nb))
                    return (DecodeResult)llama_decode(this, nb);
        }

        /// <summary>
        /// Processes an extended batch (<see cref="SafeLLamaBatchExtHandle"/>) against this context.
        /// Return codes match <see cref="Decode(LLamaBatch)"/>.
        /// </summary>
        /// <param name="batch">The extended batch to process.</param>
        /// <param name="type">Encode or decode mode (defaults to <see cref="LLamaProcessType.Decode"/>).</param>
        /// <returns>The decode/encode status code.</returns>
        public DecodeResult Process(SafeLLamaBatchExtHandle batch, LLamaProcessType type = LLamaProcessType.Decode)
        {
            ThrowIfDisposed();
            if (batch is null)
                throw new ArgumentNullException(nameof(batch));
            if (batch.IsInvalid || batch.IsClosed)
                throw new ObjectDisposedException(nameof(batch));

            lock (GlobalInferenceLock)
                return (DecodeResult)llama_process(this, type, batch);
        }
        #endregion

        #region state
        /// <summary>
        /// Get the size of the state, when saved as bytes
        /// </summary>
        public nuint GetStateSize()
        {
            return llama_state_get_size(this);
        }

        /// <summary>
        /// Get the size of the memory state for a single sequence ID, when saved as bytes
        /// </summary>
        /// <param name="sequence"></param>
        /// <returns></returns>
        public nuint GetStateSize(LLamaSeqId sequence)
        {
            return llama_state_seq_get_size(this, sequence);
        }

        /// <summary>
        /// Get the raw state of this context, encoded as bytes. Data is written into the `dest` pointer.
        /// </summary>
        /// <param name="dest">Destination to write to</param>
        /// <param name="size">Number of bytes available to write to in dest (check required size with `GetStateSize()`)</param>
        /// <returns>The number of bytes written to dest</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if dest is too small</exception>
        public unsafe nuint GetState(byte* dest, nuint size)
        {
            var required = GetStateSize();
            if (size < required)
                throw new ArgumentOutOfRangeException(nameof(size), $"Allocated space is too small, {size} < {required}");

            return llama_state_get_data(this, dest, size);
        }

        /// <summary>
        /// Get the raw state of a single sequence from this context, encoded as bytes. Data is written into the `dest` pointer.
        /// </summary>
        /// <param name="dest">Destination to write to</param>
        /// <param name="size">Number of bytes available to write to in dest (check required size with `GetStateSize()`)</param>
        /// <param name="sequence">The sequence to get state data for</param>
        /// <returns>The number of bytes written to dest</returns>
        public unsafe nuint GetState(byte* dest, nuint size, LLamaSeqId sequence)
        {
            var required = GetStateSize(sequence);
            if (size < required)
                throw new ArgumentOutOfRangeException(nameof(size), $"Allocated space is too small, {size} < {required}");

            return llama_state_seq_get_data(this, dest, size, sequence);
        }

        /// <summary>
        /// Set the raw state of this context
        /// </summary>
        /// <param name="src">The pointer to read the state from</param>
        /// <param name="size">Number of bytes that can be safely read from the pointer</param>
        /// <returns>Number of bytes read from the src pointer</returns>
        public unsafe nuint SetState(byte* src, nuint size)
        {
            return llama_state_set_data(this, src, size);
        }

        /// <summary>
        /// Set the raw state of a single sequence
        /// </summary>
        /// <param name="src">The pointer to read the state from</param>
        /// <param name="sequence">Sequence ID to set</param>
        /// <param name="size">Number of bytes that can be safely read from the pointer</param>
        /// <returns>Number of bytes read from the src pointer</returns>
        public unsafe nuint SetState(byte* src, nuint size, LLamaSeqId sequence)
        {
            return llama_state_seq_set_data(this, src, size, sequence);
        }
        #endregion

        #region timing
        /// <summary>
        /// Get performance information
        /// </summary>
        /// <returns></returns>
        public LLamaPerfContextTimings GetTimings()
        {
            return llama_perf_context(this);
        }
        
        /// <summary>
        /// Reset all performance information for this context
        /// </summary>
        public void ResetTimings()
        {
            llama_perf_context_reset(this);
        }
        #endregion

        #region Memory Management

        /// <summary>
        /// Check if the context supports memory shifting
        /// </summary>
        public bool MemoryCanShift => NativeApi.llama_memory_can_shift(llama_get_memory(this));

        /// <summary>
        /// Clear the memory
        /// </summary>
        /// <param name="data">If true, the data buffers will also be cleared together with the metadata</param>
        public void MemoryClear(bool data = true)
        {
            NativeApi.llama_memory_clear(llama_get_memory(this), data);
        }

        /// <summary>
        /// Removes all tokens that belong to the specified sequence and have positions in [p0, p1)
        /// </summary>
        /// <param name="seq"></param>
        /// <param name="p0"></param>
        /// <param name="p1"></param>
        public void MemorySequenceRemove(LLamaSeqId seq, LLamaPos p0, LLamaPos p1)
        {
            NativeApi.llama_memory_seq_rm(llama_get_memory(this), seq, p0, p1);
        }

        /// <summary>
        /// Copy all tokens that belong to the specified sequence to another sequence. Note that
        /// this does not allocate extra memory - it simply assigns the tokens to the
        /// new sequence
        /// </summary>
        /// <param name="src"></param>
        /// <param name="dest"></param>
        /// <param name="p0"></param>
        /// <param name="p1"></param>
        public void MemorySequenceCopy(LLamaSeqId src, LLamaSeqId dest, LLamaPos p0, LLamaPos p1)
        {
            NativeApi.llama_memory_seq_cp(llama_get_memory(this), src, dest, p0, p1);
        }

        /// <summary>
        /// Removes all tokens that do not belong to the specified sequence
        /// </summary>
        /// <param name="seq"></param>
        public void MemorySequenceKeep(LLamaSeqId seq)
        {
            NativeApi.llama_memory_seq_keep(llama_get_memory(this), seq);
        }

        /// <summary>
        /// Adds relative position "delta" to all tokens that belong to the specified sequence
        /// and have positions in [p0, p1)
        /// </summary>
        /// <param name="seq"></param>
        /// <param name="p0"></param>
        /// <param name="p1"></param>
        /// <param name="delta"></param>
        public void MemorySequenceAdd(LLamaSeqId seq, LLamaPos p0, LLamaPos p1, int delta)
        {
            if (!MemoryCanShift)
                throw new InvalidOperationException("Cannot shift memory (MemoryCanShift == false)");

            NativeApi.llama_memory_seq_add(llama_get_memory(this), seq, p0, p1, delta);
        }

        /// <summary>
        /// Integer division of the positions by factor of `d > 1`.<br />
        /// p0 &lt; 0 : [0,  p1]<br />
        /// p1 &lt; 0 : [p0, inf)
        /// </summary>
        /// <param name="seq"></param>
        /// <param name="p0"></param>
        /// <param name="p1"></param>
        /// <param name="divisor"></param>
        public void MemorySequenceDivide(LLamaSeqId seq, LLamaPos p0, LLamaPos p1, int divisor)
        {
            if (!MemoryCanShift)
                throw new InvalidOperationException("Cannot shift memory (MemoryCanShift == false)");

            NativeApi.llama_memory_seq_div(llama_get_memory(this), seq, p0, p1, divisor);
        }

        /// <summary>
        /// Returns the smallest position present in memory for the specified sequence
        /// </summary>
        /// <param name="seq"></param>
        /// <returns></returns>
        public LLamaPos MemorySequenceMinPosition(LLamaSeqId seq)
        {
            return NativeApi.llama_memory_seq_pos_min(llama_get_memory(this), seq);
        }

        /// <summary>
        /// Returns the largest position present in memory for the specified sequence
        /// </summary>
        /// <param name="seq"></param>
        /// <returns></returns>
        public LLamaPos MemorySequenceMaxPosition(LLamaSeqId seq)
        {
            return NativeApi.llama_memory_seq_pos_max(llama_get_memory(this), seq);
        }
        #endregion
    }
}

using System;
using System.Runtime.InteropServices;
using LLama.Exceptions;

namespace LLama.Native
{
    /// <summary>
    /// Safe handle wrapping a native <c>llama_batch_ext</c> pointer.
    /// </summary>
    // ReSharper disable once ClassNeverInstantiated.Global (instantiated by P/Invoke marshaler)
    public sealed class SafeLLamaBatchExtHandle
        : SafeLLamaHandleBase
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LLamaEmbd
        {
            public IntPtr data;
            public nuint n_rows;
            public nuint n_embd;
        }

        static SafeLLamaBatchExtHandle()
        {
            // Ensure that `NativeApi` has been loaded before calling the native methods below
            NativeApi.llama_empty_call();
        }

        /// <summary>
        /// Allocates a new extended batch associated with the specified native context.
        /// </summary>
        /// <param name="context">The context the extended batch will be processed against.</param>
        /// <returns>An owned <see cref="SafeLLamaBatchExtHandle"/>.</returns>
        /// <exception cref="ArgumentException">Thrown if <paramref name="context"/> is null, invalid, or closed.</exception>
        /// <exception cref="RuntimeError">Thrown if native allocation fails.</exception>
        public static SafeLLamaBatchExtHandle Create(SafeLLamaContextHandle context)
        {
            if (context is null || context.IsInvalid || context.IsClosed)
                throw new ArgumentException("Context handle must be valid and open.", nameof(context));

            var batch = llama_batch_ext_init(context);
            if (batch == null || batch.IsInvalid)
                throw new RuntimeError("Failed to initialize native llama_batch_ext.");

            return batch;
        }

        /// <inheritdoc />
        protected override bool ReleaseHandle()
        {
            llama_batch_ext_free(handle);
            SetHandle(IntPtr.Zero);
            return true;
        }

        private void ThrowIfDisposed()
        {
            if (IsInvalid || IsClosed)
                throw new ObjectDisposedException(nameof(SafeLLamaBatchExtHandle));
        }

        #region Public API

        /// <summary>
        /// Clears all entries in this extended batch for reuse without deallocating internal storage.
        /// </summary>
        public void Clear()
        {
            ThrowIfDisposed();
            llama_batch_ext_clear(this);
        }

        /// <summary>
        /// Adds an empty placeholder entry for <paramref name="seqId"/> to the extended batch.
        /// </summary>
        /// <param name="seqId">Sequence identifier.</param>
        /// <returns>The non-negative batch index on success, or a negative error code (<c>-1</c> full, <c>-2</c> invalid token, <c>-3</c> invalid seq_id).</returns>
        public int Add(LLamaSeqId seqId)
        {
            ThrowIfDisposed();
            return llama_batch_ext_add(this, seqId);
        }

        /// <summary>
        /// Adds a token entry to the extended batch.
        /// </summary>
        /// <param name="seqId">Sequence identifier.</param>
        /// <param name="token">Token ID.</param>
        /// <returns>The non-negative batch index on success, or a negative error code.</returns>
        public int AddToken(LLamaSeqId seqId, LLamaToken token)
        {
            ThrowIfDisposed();
            return llama_batch_ext_add_token(this, seqId, token);
        }

        /// <summary>
        /// Adds an embedding entry to the extended batch.
        /// </summary>
        /// <param name="seqId">Sequence identifier.</param>
        /// <param name="embeddings">Contiguous row-major float embedding data.</param>
        /// <param name="rows">Number of rows represented by <paramref name="embeddings"/> (defaults to 1).</param>
        /// <returns>The non-negative batch index on success, or a negative error code.</returns>
        public int AddEmbeddings(LLamaSeqId seqId, ReadOnlySpan<float> embeddings, int rows = 1)
        {
            ThrowIfDisposed();
            ValidateEmbeddings(embeddings, rows);

            unsafe
            {
                fixed (float* ptr = embeddings)
                {
                    var embd = new LLamaEmbd
                    {
                        data = (IntPtr)ptr,
                        n_rows = (nuint)rows,
                        n_embd = (nuint)(embeddings.Length / rows),
                    };
                    return llama_batch_ext_add_embd(this, seqId, embd);
                }
            }
        }

        /// <summary>
        /// Adds an entry referencing row <paramref name="row"/> of the paired context's layer-input device buffer (DFlash/DSpark).
        /// </summary>
        /// <param name="seqId">Sequence identifier.</param>
        /// <param name="row">Row index in <c>ctx_other</c>'s layer-input device buffer.</param>
        /// <returns>The non-negative batch index on success, or a negative error code.</returns>
        public int AddEmbeddingRow(LLamaSeqId seqId, int row)
        {
            ThrowIfDisposed();
            return llama_batch_ext_add_embd_row(this, seqId, row);
        }

        /// <summary>
        /// Associates an additional sequence ID with the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index returned by an add call.</param>
        /// <param name="seqId">Additional sequence identifier.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool AddSequence(int idx, LLamaSeqId seqId)
        {
            ThrowIfDisposed();
            return llama_batch_ext_add_seq(this, idx, seqId);
        }

        /// <summary>
        /// Attaches a token embedding to an existing entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="embeddings">Contiguous row-major float embedding data.</param>
        /// <param name="rows">Number of rows represented by <paramref name="embeddings"/> (defaults to 1).</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetTokenEmbedding(int idx, ReadOnlySpan<float> embeddings, int rows = 1)
        {
            ThrowIfDisposed();
            ValidateEmbeddings(embeddings, rows);

            unsafe
            {
                fixed (float* ptr = embeddings)
                {
                    var embd = new LLamaEmbd
                    {
                        data = (IntPtr)ptr,
                        n_rows = (nuint)rows,
                        n_embd = (nuint)(embeddings.Length / rows),
                    };
                    return llama_batch_ext_set_embd_token(this, idx, embd);
                }
            }
        }

        /// <summary>
        /// Attaches a host-memory hidden-state embedding (e.g., MTP state) to the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="embeddings">Contiguous row-major float state embedding data.</param>
        /// <param name="rows">Number of rows represented by <paramref name="embeddings"/> (defaults to 1).</param>
        /// <returns><c>true</c> on success; <c>false</c> if the context does not accept state embeddings.</returns>
        public bool SetStateEmbedding(int idx, ReadOnlySpan<float> embeddings, int rows = 1)
        {
            ThrowIfDisposed();
            ValidateEmbeddings(embeddings, rows);

            unsafe
            {
                fixed (float* ptr = embeddings)
                {
                    var embd = new LLamaEmbd
                    {
                        data = (IntPtr)ptr,
                        n_rows = (nuint)rows,
                        n_embd = (nuint)(embeddings.Length / rows),
                    };
                    return llama_batch_ext_set_embd_state(this, idx, embd);
                }
            }
        }

        /// <summary>
        /// Binds the entry at <paramref name="idx"/> to row <paramref name="row"/> of the <c>h_nextn</c> device buffer bound via <see cref="SafeLLamaContextHandle.SetStateSourceContext"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="row">Row index in the source context's <c>h_nextn</c> device buffer.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetStateEmbeddingRow(int idx, int row)
        {
            ThrowIfDisposed();
            return llama_batch_ext_set_embd_state_row(this, idx, row);
        }

        /// <summary>
        /// Sets whether output embeddings should be generated for the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="value"><c>true</c> to request output embeddings.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetOutputEmbeddings(int idx, bool value)
        {
            ThrowIfDisposed();
            return llama_batch_ext_set_output_embd(this, idx, value);
        }

        /// <summary>
        /// Sets whether output logits should be generated for the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="value"><c>true</c> to request output logits.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetOutputLogits(int idx, bool value)
        {
            ThrowIfDisposed();
            return llama_batch_ext_set_output_logits(this, idx, value);
        }

        /// <summary>
        /// Sets a single scalar position for the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="position">Token position.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetPosition(int idx, LLamaPos position)
        {
            ThrowIfDisposed();
            var pos = position.Value;
            return llama_batch_ext_set_pos(this, idx, ref pos);
        }

        /// <summary>
        /// Sets multi-dimensional positions (e.g., M-RoPE <c>[t, y, x, z]</c>) for the entry at <paramref name="idx"/>.
        /// </summary>
        /// <param name="idx">Entry index.</param>
        /// <param name="positions">Multi-dimensional position coordinates.</param>
        /// <returns><c>true</c> on success.</returns>
        public bool SetPositions(int idx, ReadOnlySpan<int> positions)
        {
            ThrowIfDisposed();
            if (positions.IsEmpty)
                throw new ArgumentException("Positions span must not be empty.", nameof(positions));

            unsafe
            {
                fixed (int* ptr = positions)
                    return llama_batch_ext_set_pos_multi(this, idx, ptr);
            }
        }

        private static void ValidateEmbeddings(ReadOnlySpan<float> embeddings, int rows)
        {
            if (rows <= 0)
                throw new ArgumentOutOfRangeException(nameof(rows), "Row count must be positive.");
            if (embeddings.IsEmpty || embeddings.Length % rows != 0)
                throw new ArgumentException($"Embeddings length ({embeddings.Length}) must be non-empty and evenly divisible by rows ({rows}).", nameof(embeddings));
        }

        #endregion

        #region Native API

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern SafeLLamaBatchExtHandle llama_batch_ext_init(SafeLLamaContextHandle ctx);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_batch_ext_free(IntPtr batch);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void llama_batch_ext_clear(SafeLLamaBatchExtHandle batch);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_batch_ext_add(SafeLLamaBatchExtHandle batch, LLamaSeqId seq_id);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_batch_ext_add_token(SafeLLamaBatchExtHandle batch, LLamaSeqId seq_id, LLamaToken id);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_batch_ext_add_embd(SafeLLamaBatchExtHandle batch, LLamaSeqId seq_id, LLamaEmbd embd);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_add_seq(SafeLLamaBatchExtHandle batch, int idx, LLamaSeqId seq_id);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_embd_token(SafeLLamaBatchExtHandle batch, int idx, LLamaEmbd embd);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_embd_state(SafeLLamaBatchExtHandle batch, int idx, LLamaEmbd embd);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int llama_batch_ext_add_embd_row(SafeLLamaBatchExtHandle batch, LLamaSeqId seq_id, int row);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_embd_state_row(SafeLLamaBatchExtHandle batch, int idx, int row);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_output_embd(
            SafeLLamaBatchExtHandle batch,
            int idx,
            [MarshalAs(UnmanagedType.U1)] bool value);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_output_logits(
            SafeLLamaBatchExtHandle batch,
            int idx,
            [MarshalAs(UnmanagedType.U1)] bool value);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool llama_batch_ext_set_pos(SafeLLamaBatchExtHandle batch, int idx, ref int pos);

        [DllImport(NativeApi.libraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "llama_batch_ext_set_pos")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern unsafe bool llama_batch_ext_set_pos_multi(SafeLLamaBatchExtHandle batch, int idx, int* pos);

        #endregion
    }
}
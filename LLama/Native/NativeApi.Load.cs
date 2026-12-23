using LLama.Exceptions;
using System;
using LLama.Abstractions;

namespace LLama.Native
{
    public static partial class NativeApi
    {
        static NativeApi()
        {
            // Overwrite the Dll import resolver for this assembly. The resolver gets
            // called by the runtime every time that a call into a DLL is required. The
            // resolver returns the loaded DLL handle. This allows us to take control of
            // which llama.dll is used.
            SetDllImportResolver();

            // Set flag to indicate that this point has been passed. No native library config can be done after this point.
            NativeLibraryConfig.LLama.LibraryHasLoaded = true;
            NativeLibraryConfig.Mtmd.LibraryHasLoaded = true;

            // Immediately make a call which requires loading the llama DLL. This method call
            // can't fail unless the DLL hasn't been loaded.
            try
            {
                llama_empty_call();
            }
            catch (DllNotFoundException)
            {
#if NET5_0_OR_GREATER
                throw new RuntimeError("The native library cannot be correctly loaded. It could be one of the following reasons: \n" +
                    "1. No LLamaSharp backend was installed. Please search LLamaSharp.Backend and install one of them. \n" +
                    "2. You are using a device with only CPU but installed cuda backend. Please install cpu backend instead. \n" +
                    "3. One of the dependency of the native library is missed. Please use `ldd` on linux, `dumpbin` on windows and `otool`" +
                    "to check if all the dependency of the native library is satisfied. Generally you could find the libraries under your output folder.\n" +
                    "4. Try to compile llama.cpp yourself to generate a libllama library, then use `LLama.Native.NativeLibraryConfig.WithLibrary` " +
                    "to specify it at the very beginning of your code. For more information about compilation, please refer to LLamaSharp repo on github.\n");
#else
                throw new RuntimeError("The native library cannot be correctly loaded. This app is using the netstandard2.0 build of LLamaSharp, " +
                    "which does not find and load the libraries of the installed backend automatically. .NET 8 and .NET 9 apps use this build too. \n" +
                    "1. If your app can target net10.0 or later, do that. That build of LLamaSharp loads the backend automatically. \n" +
                    "2. Otherwise, make sure a LLamaSharp.Backend package is installed, then copy all the native libraries from one of its folders " +
                    "(for example `runtimes/linux-x64/native/avx2` in your output folder) to a folder where the runtime looks for native libraries, " +
                    "usually the one that contains LLamaSharp.dll. Choose the folder that matches your OS, CPU and backend. " +
                    "The CUDA and Vulkan folders do not contain the ggml-cpu library, so for them also copy that library from a CPU folder, such as `avx2`. \n" +
                    "3. If the libraries are already there, one of their dependencies may be missing. Please use `ldd` on linux, `dumpbin` on windows " +
                    "or `otool` on macOS to check them.\n");
#endif
            }

            // Now that the "loaded" flag is set configure logging in llama.cpp
            if (NativeLibraryConfig.LLama.LogCallback != null)
                NativeLogConfig.llama_log_set(NativeLibraryConfig.LLama.LogCallback);

            // Init llama.cpp backend
            llama_backend_init();
        }

#if NET5_0_OR_GREATER
        private static IntPtr _loadedLlamaHandle;
        private static IntPtr _loadedMtmdHandle;
#endif

        private static void SetDllImportResolver()
        {
            // NativeLibrary is not available on older runtimes. We'll have to depend on
            // the normal runtime dll resolution there.
#if NET5_0_OR_GREATER
            if (OperatingSystem.IsAndroid())
            {
                // Android doesn't support DllImportResolver, so we have to rely on the default search path
                return;
            }

            NativeLibrary.SetDllImportResolver(typeof(NativeApi).Assembly, (name, _, _) =>
            {
                if (name == "llama")
                {
                    // If we've already loaded llama return the handle that was loaded last time.
                    if (_loadedLlamaHandle != IntPtr.Zero)
                        return _loadedLlamaHandle;

                    // Try to load a preferred library, based on CPU feature detection
                    _loadedLlamaHandle = NativeLibraryUtils.TryLoadLibrary(NativeLibraryConfig.LLama, out _loadedLLamaLibrary);
                    return _loadedLlamaHandle;
                }

                if (name == ggmlLibraryName || name == ggmlBaseLibraryName)
                {
                    // ggml and ggml-base are loaded by full path as dependencies of llama, so the default runtime
                    // resolution cannot be relied on to find them by name (it fails on macOS). Make sure llama (and
                    // therefore its dependencies) has been loaded, then return the dependency handle.
                    if (_loadedLlamaHandle == IntPtr.Zero)
                        _loadedLlamaHandle = NativeLibraryUtils.TryLoadLibrary(NativeLibraryConfig.LLama, out _loadedLLamaLibrary);

                    return name == ggmlLibraryName ? NativeLibraryUtils.LoadedGgmlHandle : NativeLibraryUtils.LoadedGgmlBaseHandle;
                }

                if (name == "mtmd")
                {
                    // If we've already loaded Mtmd return the handle that was loaded last time.
                    if (_loadedMtmdHandle != IntPtr.Zero)
                        return _loadedMtmdHandle;

                    // Try to load a preferred library, based on CPU feature detection
                    _loadedMtmdHandle = NativeLibraryUtils.TryLoadLibrary(NativeLibraryConfig.Mtmd, out _loadedMtmdLibrary);
                    return _loadedMtmdHandle;
                }

                // Return null pointer to indicate that nothing was loaded.
                return IntPtr.Zero;
            });
#endif
        }

        /// <summary>
        /// Get the loaded native library. If you are using netstandard2.0, it will always return null.
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        public static INativeLibrary? GetLoadedNativeLibrary(NativeLibraryName name)
        {
            return name switch
            {
                NativeLibraryName.LLama => _loadedLLamaLibrary,
                NativeLibraryName.Mtmd => _loadedMtmdLibrary,
                _ => throw new ArgumentException($"Library name {name} is not found.")
            };
        }

        internal const string libraryName = "llama";
        internal const string mtmdLibraryName = "mtmd";
        internal const string ggmlLibraryName = "ggml";
        internal const string ggmlBaseLibraryName = "ggml-base";

        private static INativeLibrary? _loadedLLamaLibrary = null;
        private static INativeLibrary? _loadedMtmdLibrary = null;
    }
}

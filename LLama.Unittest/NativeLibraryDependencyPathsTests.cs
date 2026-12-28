using LLama.Native;
using System.Runtime.InteropServices;

namespace LLama.Unittest
{
    public class NativeLibraryDependencyPathsTests
    {
        private static string Normalize(string path) => path.Replace('\\', '/');

        [Fact]
        public void WindowsArm64VulkanLoadsCpuFromNativeFolderAndVulkanFromItsOwnFolder()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, false, true, AvxLevel.None);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.Windows, "win-arm64", "", ".dll", "runtimes/win-arm64/native/vulkan", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/win-arm64/native/vulkan/ggml-base.dll",
                "runtimes/win-arm64/native/ggml-cpu.dll",
                "runtimes/win-arm64/native/vulkan/ggml-vulkan.dll",
                "runtimes/win-arm64/native/vulkan/ggml.dll",
            ], paths);
        }

        [Fact]
        public void LinuxArm64VulkanLoadsVulkanBackend()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, false, true, AvxLevel.None);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.Linux, "linux-arm64", "lib", ".so", "runtimes/linux-arm64/native/vulkan", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/linux-arm64/native/vulkan/libggml-base.so",
                "runtimes/linux-arm64/native/libggml-cpu.so",
                "runtimes/linux-arm64/native/vulkan/libggml-vulkan.so",
                "runtimes/linux-arm64/native/vulkan/libggml.so",
            ], paths);
        }

        [Fact]
        public void WindowsArm64CpuLoadsCpuFromNativeFolder()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, false, false, AvxLevel.None);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.Windows, "win-arm64", "", ".dll", "runtimes/win-arm64/native", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/win-arm64/native/ggml-base.dll",
                "runtimes/win-arm64/native/ggml-cpu.dll",
                "runtimes/win-arm64/native/ggml.dll",
            ], paths);
        }

        [Fact]
        public void WindowsX64VulkanStillUsesAvxFolderForCpu()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, false, true, AvxLevel.Avx2);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.Windows, "win-x64", "", ".dll", "runtimes/win-x64/native/vulkan", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/win-x64/native/vulkan/ggml-base.dll",
                "runtimes/win-x64/native/avx2/ggml-cpu.dll",
                "runtimes/win-x64/native/vulkan/ggml-vulkan.dll",
                "runtimes/win-x64/native/vulkan/ggml.dll",
            ], paths);
        }

        [Fact]
        public void LinuxX64CudaLoadsCudaBackend()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, true, false, AvxLevel.Avx512);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.Linux, "linux-x64", "lib", ".so", "runtimes/linux-x64/native/cuda12", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/linux-x64/native/cuda12/libggml-base.so",
                "runtimes/linux-x64/native/avx512/libggml-cpu.so",
                "runtimes/linux-x64/native/cuda12/libggml-cuda.so",
                "runtimes/linux-x64/native/cuda12/libggml.so",
            ], paths);
        }

        [Fact]
        public void OsxArm64LoadsMetalAndBlasFromTheSameFolder()
        {
            var metadata = new NativeLibraryMetadata(NativeLibraryName.LLama, false, false, AvxLevel.None);

            var paths = NativeLibraryUtils.GetDependencyPaths(OSPlatform.OSX, "osx-arm64", "lib", ".dylib", "runtimes/osx-arm64/native", metadata)
                .Select(Normalize).ToArray();

            Assert.Equal(
            [
                "runtimes/osx-arm64/native/libggml-base.dylib",
                "runtimes/osx-arm64/native/libggml-cpu.dylib",
                "runtimes/osx-arm64/native/libggml-metal.dylib",
                "runtimes/osx-arm64/native/libggml-blas.dylib",
                "runtimes/osx-arm64/native/libggml.dylib",
            ], paths);
        }
    }
}

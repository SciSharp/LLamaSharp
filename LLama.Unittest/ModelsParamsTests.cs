using LLama.Common;
using System.Runtime.InteropServices;
using System.Text.Json;
using LLama.Abstractions;
using LLama.Exceptions;
using LLama.Extensions;
using LLama.Native;

namespace LLama.Unittest
{
    public class ModelsParamsTests
    {
        [Fact]
        public void SerializeRoundTripSystemTextJson()
        {
            var options = new JsonSerializerOptions()
            {
                WriteIndented = true,
            };

            var expected = new ModelParams("abc/123")
            {
                BatchSize = 17,
                ContextSize = 42,
                GpuLayerCount = 111,
                MoeCacheSize = 123456789,
                TensorSplits = { [0] = 3 },
                Devices = { "Vulkan1", "CPU" },
                MetadataOverrides =
                {
                    new MetadataOverride("hello", true),
                    new MetadataOverride("world", 17),
                    new MetadataOverride("cats", 17f),
                    new MetadataOverride("name", "cafe\u00e9 \"quoted\""),
                }
            };

            var json = JsonSerializer.Serialize(expected, options);
            var actual = JsonSerializer.Deserialize<ModelParams>(json, options)!;

            // Cannot compare splits with default equality, check they are sequence equal and then set to null
            Assert.True(expected.TensorSplits.SequenceEqual(actual.TensorSplits));
            actual.TensorSplits = null!;
            expected.TensorSplits = null!;

            // Cannot compare overrides with default equality, check they are sequence equal and then set to null
            Assert.True(expected.MetadataOverrides.SequenceEqual(actual.MetadataOverrides));
            actual.MetadataOverrides = null!;
            expected.MetadataOverrides = null!;

            // Same deal
            Assert.True(expected.TensorBufferOverrides.SequenceEqual(actual.TensorBufferOverrides));
            actual.TensorBufferOverrides = null!;
            expected.TensorBufferOverrides = null!;

            // Same deal
            Assert.True(expected.Devices.SequenceEqual(actual.Devices));
            actual.Devices = null!;
            expected.Devices = null!;

            // Check encoding is the same
            var b1 = expected.Encoding.GetBytes("Hello");
            var b2 = actual.Encoding.GetBytes("Hello");
            Assert.True(b1.SequenceEqual(b2));

            Assert.Equal(expected, actual);
        }

        [Fact]
        public void MetadataOverrideStringEquality()
        {
            Assert.Equal(new MetadataOverride("key", "value"), new MetadataOverride("key", "value"));
            Assert.NotEqual(new MetadataOverride("key", "value"), new MetadataOverride("key", "other"));
        }

        [Fact]
        public unsafe void MetadataOverrideStringIsPassedToNativeParams()
        {
            var @params = new ModelParams("abc/123")
            {
                MetadataOverrides = { new MetadataOverride("key", "cafe\u00e9") },
            };

            using var disposer = @params.ToLlamaModelParams(out var result);

            Assert.Equal(LLamaModelKvOverrideType.String, result.kv_overrides[0].Tag);
            Assert.Equal("cafe\u00e9", Marshal.PtrToStringUTF8((IntPtr)result.kv_overrides[0].StringValue));
        }

        [Fact]
        public void MetadataOverrideStringLeavesRoomForNullTerminator()
        {
            _ = new MetadataOverride("key", new string('a', 127));
            Assert.Throws<ArgumentException>(() => new MetadataOverride("key", new string('a', 128)));
        }

        [Fact]
        public void UnknownDeviceThrows()
        {
            var @params = new ModelParams("abc/123")
            {
                Devices = { "NoSuchDevice" },
            };

            var ex = Assert.Throws<UnknownDeviceException>(() => @params.ToLlamaModelParams(out _));

            Assert.Equal("NoSuchDevice", ex.RequestedDevice);
            Assert.Contains("CPU", ex.AvailableDevices);
            Assert.Contains("NoSuchDevice", ex.Message);
            Assert.Contains("CPU", ex.Message);
        }

        [Fact]
        public unsafe void DeviceNameMatchIsCaseInsensitive()
        {
            var @params = new ModelParams("abc/123")
            {
                Devices = { "cpu" },
            };

            using var disposer = @params.ToLlamaModelParams(out var result);

            Assert.True(result.devices != null);
            Assert.NotEqual(IntPtr.Zero, result.devices[0]);
            Assert.Equal(IntPtr.Zero, result.devices[1]);
        }
    }
}

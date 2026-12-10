using System;
using System.Runtime.InteropServices;
using GameHelper.Core.Native;
using Xunit;

namespace GameHelper.Tests
{
    public class NativeMethodsTests
    {
        [Fact]
        public void InputStructHasTheWin32Size()
        {
            // SendInput rejects every event when cbSize isn't sizeof(INPUT): 40 bytes on x64.
            var input = typeof(NativeMethods).GetNestedType("INPUT", System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(input);
            Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf(input));
        }
    }
}

using System.ComponentModel;
using Suizhai.Native;
using Suizhai.Ocr;

namespace Suizhai.Tests;

/// <summary>截图识字截屏路径回归测试：防止向 Graphics.CopyFromScreen 传入非 [Flags] 组合枚举导致静默失败。</summary>
public class ScreenSnipperTests
{
    [Fact]
    public void CaptureScreen_returns_null_for_non_positive_bounds()
    {
        Assert.Null(ScreenSnipper.CaptureScreen(new NativeMethods.RECT { Left = 10, Top = 10, Right = 10, Bottom = 20 }));
        Assert.Null(ScreenSnipper.CaptureScreen(new NativeMethods.RECT { Left = 10, Top = 20, Right = 30, Bottom = 10 }));
    }

    [Fact]
    public void CaptureScreen_captures_valid_region_without_invalid_enum_argument()
    {
        try
        {
            var image = ScreenSnipper.CaptureScreen(new NativeMethods.RECT { Left = 0, Top = 0, Right = 16, Bottom = 16 });
            Assert.NotNull(image);
            Assert.True(image.IsFrozen);
            Assert.Equal(16, image.PixelWidth);
            Assert.Equal(16, image.PixelHeight);
        }
        catch (Win32Exception) when (!Environment.UserInteractive)
        {
            // 非交互式会话可能没有可截取桌面 DC，但不得先抛出 InvalidEnumArgumentException
        }
    }
}

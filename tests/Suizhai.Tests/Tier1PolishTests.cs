using Suizhai.Core;
using Suizhai.Ui;

namespace Suizhai.Tests;

/// <summary>第一档体验精修回归测试：译文编辑自动保存、回顾卡片双语展示、拖入图片保留原图。</summary>
public class Tier1PolishTests
{
    static readonly byte[] SamplePng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D,
        0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53, 0xDE, 0x00, 0x00, 0x00,
        0x0C, 0x49, 0x44, 0x41, 0x54, 0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0x00,
        0x00, 0x03, 0x01, 0x01, 0x00, 0x18, 0xDD, 0x8D, 0xB0, 0x00, 0x00, 0x00,
        0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Fact]
    public void Detail_editing_translation_marks_dirty_and_saves_to_store()
    {
        using var fixture = new LibraryFixture();
        var id = fixture.Services.Excerpts.Add(new ExcerptDraft { Body = "Hello world", Translation = "旧译文" });
        var vm = fixture.Open();
        vm.ShowExcerpt(id, "");

        Assert.Equal("旧译文", vm.Detail.Translation);
        vm.Detail.Translation = "你好世界（已润色）";
        Assert.True(vm.Detail.IsDirty);
        Assert.True(vm.Detail.Save());
        Assert.Equal("你好世界（已润色）", fixture.Services.Excerpts.Get(id)!.Translation);
    }

    [Fact]
    public void Review_session_exposes_bilingual_translation_and_live_remembered_count()
    {
        using var fixture = new LibraryFixture();
        var a = fixture.Services.Excerpts.Add(new ExcerptDraft { Body = "Term A", Translation = "术语甲" });
        var b = fixture.Services.Excerpts.Add(new ExcerptDraft { Body = "Term B", Translation = "术语乙" });
        fixture.Services.Reviews.Add([a, b], DateTime.Today);

        var vm = fixture.Open();
        vm.ReviewSession.Start();
        Assert.True(vm.ReviewSession.HasTranslation);
        Assert.Equal("术语甲", vm.ReviewSession.Translation);
        Assert.Equal("第 1 / 2 条", vm.ReviewSession.Progress);

        vm.ReviewSession.RevealCommand.Execute(null);
        vm.ReviewSession.RememberCommand.Execute(null);
        Assert.Equal("第 2 / 2 条 · 已记住 1", vm.ReviewSession.Progress);
        Assert.Equal("术语乙", vm.ReviewSession.Translation);
    }

    [Fact]
    public void ImportDropped_preserves_image_attachment_even_without_ocr_text()
    {
        using var fixture = new LibraryFixture();
        var imagePath = Path.Combine(fixture.Services.DataDirectory, "chart.png");
        File.WriteAllBytes(imagePath, SamplePng);

        var vm = fixture.Open();
        vm.ImportDropped([new DroppedPiece("chart", "", "ocr+file", imagePath)], []);

        var created = Assert.Single(fixture.Services.Excerpts.Query(new ExcerptFilter()));
        Assert.Single(fixture.Services.Attachments.ForExcerpt(created.Id));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("https://example.com/\r\nmalicious")]
    [InlineData("cmd.exe")]
    public void ShellLaunch_rejects_unsafe_urls_and_control_characters(string unsafeUrl)
    {
        var err = ShellLaunch.OpenUrl(unsafeUrl);
        Assert.NotNull(err);
    }

    [Fact]
    public void ShellLaunch_rejects_quoted_or_missing_local_paths()
    {
        Assert.NotNull(ShellLaunch.RevealFile("C:\\temp\\bad\"arg.txt"));
        Assert.NotNull(ShellLaunch.OpenFolder("C:\\nonexistent-suizhai-dir-987654321"));
    }
}

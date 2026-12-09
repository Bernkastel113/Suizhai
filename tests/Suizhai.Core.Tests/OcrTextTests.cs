using Suizhai.Core.Ocr;

namespace Suizhai.Core.Tests;

public class OcrTextTests
{
    [Fact]
    public void Chinese_characters_are_joined_without_spaces()
    {
        Assert.Equal("缓存击穿是指热点失效。", OcrText.JoinWords(["缓", "存", "击穿", "是", "指", "热点", "失效", "。"]));
    }

    [Fact]
    public void Western_words_keep_spaces()
    {
        Assert.Equal("Hello, world. Use git rebase -i", OcrText.JoinWords(["Hello", ",", "world", ".", "Use", "git", "rebase", "-i"]));
    }

    [Fact]
    public void Mixed_text_has_no_space_between_chinese_and_english()
    {
        // 中文排版里中英文之间是否加空格见仁见智；识别结果统一不加，保持原样更稳妥
        Assert.Equal("使用Redis缓存，QPS提升3倍", OcrText.JoinWords(["使", "用", "Redis", "缓", "存", "，", "QPS", "提", "升", "3", "倍"]));
        Assert.Equal("版本1.4.0发布", OcrText.JoinWords(["版", "本", " 1.4.0 ", "发", "布"]));
    }

    [Fact]
    public void Lines_are_joined_with_newlines_and_blank_lines_dropped()
    {
        Assert.Equal("第一行\nsecond line", OcrText.JoinLines([["第", "一", "行"], [], [" "], ["second", "line"]]));
    }
}

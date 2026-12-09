namespace Suizhai.Core.Tests;

public class TextTidyTests
{
    [Fact]
    public void Merges_pdf_hard_wraps_in_chinese_without_spaces()
    {
        var input = "随摘是一个本地运行的摘录工具，在任何软件里选中文\n字，按快捷键，确认后保存到分类里，之后可以随时搜\n索、查看和导出。";
        Assert.Equal("随摘是一个本地运行的摘录工具，在任何软件里选中文字，按快捷键，确认后保存到分类里，之后可以随时搜索、查看和导出。",
            TextTidy.Tidy(input));
    }

    [Fact]
    public void Keeps_paragraph_end_when_last_line_is_short()
    {
        var input = "第一段第一行的文字排得满满的一直到行尾为止啊\n第一段第二行也是满的一直到这一行的行尾为止\n第一段结束。\n第二段第一行的文字也排得满满的一直到行尾为\n止。";
        Assert.Equal("第一段第一行的文字排得满满的一直到行尾为止啊第一段第二行也是满的一直到这一行的行尾为止第一段结束。\n第二段第一行的文字也排得满满的一直到行尾为止。",
            TextTidy.Tidy(input));
    }

    [Fact]
    public void Joins_sentence_ending_exactly_at_line_end_in_wrapped_text()
    {
        var input = "这一行刚好在行尾结束了一句话并且排满了整行。\n下一句接着写在第二行上面而且也排得满满的啊\n最后一行。";
        Assert.Equal("这一行刚好在行尾结束了一句话并且排满了整行。下一句接着写在第二行上面而且也排得满满的啊最后一行。", TextTidy.Tidy(input));
    }

    [Fact]
    public void Keeps_headings_lists_and_web_paragraphs()
    {
        var heading = "第三章\n这里是正文内容，一行很长很长的正文内容，一直写到这一行的末尾才换\n行继续。";
        Assert.StartsWith("第三章\n这里是正文内容", TextTidy.Tidy(heading));

        var list = "需要准备的东西如下面所列出的这些，请提前准备好：\n1. 身份证\n2. 照片\n- 其他材料";
        Assert.Equal(list, TextTidy.Tidy(list));

        // 网页上每段一行，各段长短不一：不是排版断行，保持原样
        var web = "这是第一段，网页上一整段文字在一行里，后面以句号结束，长度比较长，超过了一般书页一行能排下的字数，所以不会被当成折行。\n短的第二段。\n第三段也是一整段文字放在一行里，同样以句号结束，长度也比较长，超过书页一行的字数。";
        Assert.Equal(web, TextTidy.Tidy(web));
    }

    [Fact]
    public void Joins_english_lines_with_space_and_fixes_hyphenation()
    {
        var input = "The quick brown fox jumps over the lazy dog and keeps run-\nning across the field until it reaches the river bank where\nit stops.";
        Assert.Equal("The quick brown fox jumps over the lazy dog and keeps running across the field until it reaches the river bank where it stops.",
            TextTidy.Tidy(input));
    }

    [Fact]
    public void Removes_extra_spaces_between_chinese_characters()
    {
        Assert.Equal("截图识字的结果，有时会多出空格。", TextTidy.Tidy("截图 识字 的 结果 ， 有时会多出  空格 。"));
        // 中英之间的空格保留，英文单词之间的多个空格合成一个
        Assert.Equal("使用 Windows 自带的 OCR engine", TextTidy.Tidy("使用 Windows 自带的 OCR   engine"));
    }

    [Fact]
    public void Converts_halfwidth_punctuation_next_to_chinese()
    {
        Assert.Equal("你好，世界！今天几号？我说：好的。", TextTidy.Tidy("你好,世界!今天几号?我说:好的."));
        Assert.Equal("这是（括号里的说明）文字", TextTidy.Tidy("这是(括号里的说明)文字"));
        Assert.Equal("等一下……", TextTidy.Tidy("等一下..."));
    }

    [Fact]
    public void Leaves_numbers_urls_and_filenames_alone()
    {
        Assert.Equal("价格是1,000元，圆周率约3.14，时间12:30", TextTidy.Tidy("价格是1,000元，圆周率约3.14，时间12:30"));
        Assert.Equal("网址：https://example.com/a?b=1,2", TextTidy.Tidy("网址:https://example.com/a?b=1,2"));
        Assert.Equal("打开文件.txt看看", TextTidy.Tidy("打开文件.txt看看"));
        Assert.Equal("Hello, world. (This is fine.)", TextTidy.Tidy("Hello, world. (This is fine.)"));
    }

    [Fact]
    public void Converts_fullwidth_letters_and_digits()
    {
        Assert.Equal("版本2024，ABC", TextTidy.Tidy("版本２０２４，ＡＢＣ"));
    }

    [Fact]
    public void Collapses_blank_lines_and_strips_indent()
    {
        Assert.Equal("第一段。\n\n第二段。", TextTidy.Tidy("　　第一段。\n\n\n\n　　第二段。  "));
    }

    [Fact]
    public void Indented_line_starts_new_paragraph()
    {
        var input = "　　第一段的文字排得很满一直写到这一行的最后面\n结束了。\n　　第二段开始。";
        Assert.Equal("第一段的文字排得很满一直写到这一行的最后面结束了。\n第二段开始。", TextTidy.Tidy(input));
    }

    [Fact]
    public void Tidy_is_stable_on_its_own_output()
    {
        var input = "随摘是一个本地运行的摘录工具，在任何软件里选中文\n字，按快捷键，确认后保存到分类里。\n\n第二段 , 有空格 。";
        var once = TextTidy.Tidy(input);
        Assert.Equal(once, TextTidy.Tidy(once));
    }

    [Fact]
    public void Empty_or_whitespace_is_unchanged()
    {
        Assert.Equal("", TextTidy.Tidy(""));
        Assert.Equal("  ", TextTidy.Tidy("  "));
    }
}

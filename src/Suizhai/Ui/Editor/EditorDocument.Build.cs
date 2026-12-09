using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Suizhai.Ui.Editor;

/// <summary>排版时一段文字带的格式：全部直接设在 Run 上（和 WPF 自己的加粗、斜体等命令一样），切换格式时不用拆外层元素。</summary>
internal readonly record struct RunFormat(bool Bold, bool Italic, bool Strike, Brush? Highlight, FontFamily? Code)
{
    public Run Apply(Run run)
    {
        if (Bold) run.FontWeight = FontWeights.Bold;
        if (Italic) run.FontStyle = FontStyles.Italic;
        if (Strike) run.TextDecorations = TextDecorations.Strikethrough;
        if (Highlight is not null) run.Background = Highlight;
        if (Code is not null) run.FontFamily = Code;
        return run;
    }
}

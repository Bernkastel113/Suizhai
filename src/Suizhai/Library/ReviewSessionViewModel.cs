using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Review;

namespace Suizhai.Library;

/// <summary>
/// 回顾模式：一张一张地复习今天到期的摘录。先显示来源和备注，按空格（或点"显示正文"）再看正文，
/// 然后选"记住了"（间隔往后排）、"再看看"（明天再来）或"不再回顾"（移出回顾）。Ctrl+Z 撤回上一张的选择。
/// </summary>
public sealed partial class ReviewSessionViewModel : ObservableObject
{
    readonly LibraryViewModel _owner;
    List<long> _queue = [];
    int _index;
    int _remembered, _again, _stopped;

    /// <summary>已经回答过的（撤回用）：摘录、回答之前的计划、选了什么。</summary>
    readonly Stack<(long Id, ReviewItem Before, ReviewOutcome Outcome)> _answered = new();

    internal ReviewSessionViewModel(LibraryViewModel owner) => _owner = owner;

    AppServices Services => _owner.Services;

    [ObservableProperty] bool _isOpen;
    [ObservableProperty] bool _revealed;
    [ObservableProperty] bool _finished;
    [ObservableProperty] string _progress = "";
    [ObservableProperty] double _progressValue;
    [ObservableProperty] string _sourceTitle = "";
    [ObservableProperty] string _sourceMeta = "";
    [ObservableProperty] string _note = "";
    [ObservableProperty] string _body = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranslation))]
    string _translation = "";
    public bool HasTranslation => Translation.Length > 0;
    [ObservableProperty] string _rememberHint = "";
    [ObservableProperty] string _finishedTitle = "";
    [ObservableProperty] string _finishedText = "";
    [ObservableProperty] bool _canUndo;

    public long? CurrentId => !Finished && _index < _queue.Count ? _queue[_index] : null;

    /// <summary>开始复习今天到期的摘录（概览里的"开始回顾"、命令面板）。</summary>
    public void Start()
    {
        _queue = Services.Reviews.Due(DateTime.Today).ToList();
        _index = 0;
        _remembered = _again = _stopped = 0;
        _answered.Clear();
        CanUndo = false;
        IsOpen = true;
        ShowCurrent();
    }

    void ShowCurrent()
    {
        // 跳过复习中途被删掉的
        while (_index < _queue.Count && Services.Excerpts.Get(_queue[_index]) is not { DeletedAt: null }) _queue.RemoveAt(_index);
        Revealed = false;
        if (_index >= _queue.Count)
        {
            Finish();
            return;
        }
        Finished = false;
        var e = Services.Excerpts.Get(_queue[_index])!;
        var item = Services.Reviews.Get(e.Id);
        Progress = _remembered > 0 ? $"第 {_index + 1} / {_queue.Count} 条 · 已记住 {_remembered}" : $"第 {_index + 1} / {_queue.Count} 条";
        ProgressValue = (double)_index / _queue.Count;
        var title = SourceNames.Display(e.SourceTitle, e.SourceApp, e.SourceUrl);
        SourceTitle = title.Length > 0 ? title : "手动备忘";
        SourceMeta = string.Join(" · ", new[]
        {
            e.CategoryName, $"保存于 {LibraryFormat.Time(e.CreatedAt)}",
            item is { Reviews: > 0 } ? $"第 {item.Reviews + 1} 次复习" : "第一次复习",
            e.Tags.Count > 0 ? string.Join("、", e.Tags.Select(t => "#" + t)) : "",
        }.Where(s => s.Length > 0));
        Note = e.Note;
        Body = e.Body;
        Translation = e.Translation;
        RememberHint = $"{SpacedReview.Describe(SpacedReview.NextInterval(item?.IntervalDays ?? 0, ReviewOutcome.Remembered))}再出现";
        OnPropertyChanged(nameof(CurrentId));
    }

    void Finish()
    {
        Finished = true;
        Revealed = false;
        ProgressValue = 1;
        Progress = _queue.Count > 0 ? $"{_queue.Count} / {_queue.Count}" : "";
        if (_queue.Count == 0)
        {
            FinishedTitle = "今天没有要复习的";
            var next = Services.Reviews.NextDueAfter(DateTime.Today);
            FinishedText = next is { } d ? $"下一批在{SpacedReview.Describe((int)(d - DateTime.Today).TotalDays)}。" : "在摘录上点“加入回顾”，它就会按间隔回到这里。";
        }
        else
        {
            FinishedTitle = "今天的复习做完了";
            FinishedText = string.Join("，", new[]
            {
                _remembered > 0 ? $"记住了 {_remembered} 条" : "",
                _again > 0 ? $"{_again} 条明天再看" : "",
                _stopped > 0 ? $"{_stopped} 条不再回顾" : "",
            }.Where(s => s.Length > 0)) + "。";
        }
        OnPropertyChanged(nameof(CurrentId));
    }

    [RelayCommand]
    void Reveal()
    {
        if (!Finished) Revealed = true;
    }

    [RelayCommand]
    void Remember() => Answer(ReviewOutcome.Remembered);

    [RelayCommand]
    void Again() => Answer(ReviewOutcome.Again);

    [RelayCommand]
    void Stop() => Answer(ReviewOutcome.Stop);

    void Answer(ReviewOutcome outcome)
    {
        if (CurrentId is not { } id) return;
        if (!Revealed && outcome != ReviewOutcome.Stop)
        {
            // 还没看正文就选：先翻过来
            Revealed = true;
            return;
        }
        ReviewItem? before;
        try { before = Services.Reviews.Record(id, outcome, DateTime.Today); }
        catch (Exception ex)
        {
            Services.Log.Event("review-error", ex.GetType().Name);
            FinishedText = ex.Message;
            return;
        }
        if (before is not null) _answered.Push((id, before, outcome));
        CanUndo = _answered.Count > 0;
        switch (outcome)
        {
            case ReviewOutcome.Remembered: _remembered++; break;
            case ReviewOutcome.Again: _again++; break;
            default: _stopped++; break;
        }
        _index++;
        ShowCurrent();
    }

    /// <summary>撤回上一张的选择，回到那一张。</summary>
    [RelayCommand]
    void Undo()
    {
        if (_answered.Count == 0) return;
        var (id, before, outcome) = _answered.Pop();
        Services.Reviews.Restore([before]);
        switch (outcome)
        {
            case ReviewOutcome.Remembered: _remembered--; break;
            case ReviewOutcome.Again: _again--; break;
            default: _stopped--; break;
        }
        _index = Math.Max(0, Math.Min(_index - 1, _queue.Count));
        if (_index >= _queue.Count || _queue[_index] != id) _queue.Insert(_index, id);
        CanUndo = _answered.Count > 0;
        ShowCurrent();
        Revealed = true;
    }

    /// <summary>在摘录库里打开这一张（退出回顾）。</summary>
    [RelayCommand]
    void OpenInLibrary()
    {
        if (CurrentId is not { } id) return;
        Close();
        _owner.ShowExcerpt(id, "");
    }

    [RelayCommand]
    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _owner.OnReviewSessionClosed();
    }
}

using System;
using System.ComponentModel;

namespace ABLyrics.App.Services;

/// <summary>
/// 歌词加载步骤的状态机。coordinator 在 LoadLyricsAsync 各分支调用，
/// UI 订阅事件决定何时启动/取消 2 秒自动清空计时器。
/// 不持有 Dispatcher —— 纯状态机，便于单测。
/// </summary>
public sealed class LyricsStatusReporter : INotifyPropertyChanged
{
    private string _statusText = string.Empty;
    private LyricsStatusState _statusState = LyricsStatusState.None;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public LyricsStatusState StatusState
    {
        get => _statusState;
        private set
        {
            if (_statusState == value) return;
            _statusState = value;
            OnPropertyChanged(nameof(StatusState));
        }
    }

    public event Action? LoadingStarted;
    public event Action? LoadingSucceeded;
    public event Action? LoadingFailed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void BeginLoading(string source)
    {
        StatusText = $"正在尝试 {source}…";
        StatusState = LyricsStatusState.Loading;
        LoadingStarted?.Invoke();
    }

    public void MarkSuccess()
    {
        // 保留当前 StatusText（一般是 "正在尝试 X..."），仅切换状态
        StatusState = LyricsStatusState.Success;
        LoadingSucceeded?.Invoke();
    }

    public void MarkFailure(string source)
    {
        StatusText = ResolveFailureText(source);
        StatusState = LyricsStatusState.Failure;
        LoadingFailed?.Invoke();
    }

    public void Clear()
    {
        StatusText = string.Empty;
        StatusState = LyricsStatusState.None;
    }

    /// <summary>
    /// 非加载路径的纯信息提示（"已连接 Spotify"、"正在监听播放…" 等），
    /// 不触发任何加载事件，状态置 None（不会触发 UI 的 2 秒清空逻辑）。
    /// </summary>
    public void SetInfo(string text)
    {
        StatusText = text;
        StatusState = LyricsStatusState.None;
    }

    /// <summary>
    /// 非加载路径的错误提示（Spotify 限流、连接失败、未配置播放源等），
    /// 视为 Failure 态但不参与 2 秒自动清空逻辑（由 UI 自行决定保留）。
    /// </summary>
    public void SetError(string text)
    {
        StatusText = text;
        StatusState = LyricsStatusState.Failure;
        LoadingFailed?.Invoke();
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string ResolveFailureText(string source) => source switch
    {
        "LRCLIB" => "lrclib 未找到歌词",
        "Netease" => "Netease 未找到歌词",
        "Local" => "本地未找到歌词",
        "Final" => "暂无歌词",
        "Override" => "覆盖项源暂不可用，请稍候重试",
        _ => $"{source} 未找到歌词",
    };
}

public enum LyricsStatusState
{
    None,
    Loading,
    Success,
    Failure,
}
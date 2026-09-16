namespace ABLyrics.App.Services.Playback;

/// <summary>
/// SMTC 会话读取抽象。便于单测注入 fake，不依赖真实 WinRT。
/// </summary>
internal interface ISystemMediaSessionReader
{
    /// <summary>读取当前会话；无会话时返回 <see cref="SystemMediaSessionSnapshot.Empty"/>。</summary>
    Task<SystemMediaSessionSnapshot> ReadCurrentSessionAsync(CancellationToken cancellationToken);

    /// <summary>开始监听会话变化。**必须幂等**：重复调用不产生重复订阅。</summary>
    void StartWatching();

    /// <summary>停止监听并释放订阅。</summary>
    void StopWatching();

    /// <summary>会话内容变化（曲目/进度/播放态）。</summary>
    event EventHandler<SystemMediaSessionSnapshot>? SessionChanged;
}

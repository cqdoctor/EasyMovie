using System;
using System.Windows.Threading;

namespace EasyMovie.Client.Helpers;

/// <summary>
/// 把一段工作推迟到"当前这一帧画完之后"再执行（Render 之后、用户输入之后）。
///
/// 背景（2026-11-25 实测固化，勿改成直接调用）：
/// Microsoft.Data.Sqlite 的 async API **并不真正异步**——SQLite 没有异步 IO，
/// `await query.ToListAsync()` 会在调用线程上同步跑完整个查询。
/// 各页面的 <c>IsVisibleChanged</c> 里写着"切过去就刷新数据"，
/// 于是切页时查询直接压在 UI 线程上，首帧渲染被堵住。
///
/// 实测（--navbench，全部页面已预热、构造 0ms）：
///   Movies 1368ms / Categories 939ms / Statistics 749ms / Diary 756ms / Heatmap 555ms
/// 而**没有**可见性刷新的页面（Settings / Relation / News / AI）第二轮只要 4~10ms。
/// 这组对照就是"慢在可见性刷新触发的同步查询，而不是页面构造"的直接证据。
///
/// <see cref="DispatcherPriority.Background"/>(4) 低于 Render(7) 与 Input(5)：
/// 新页面先渲染出来、用户点击优先响应，把数据刷新让到之后。
/// </summary>
public static class UiDefer
{
    /// <summary>把 <paramref name="work"/> 排到本帧渲染完成之后执行。</summary>
    public static void AfterFirstFrame(Action work)
        => Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, work);
}

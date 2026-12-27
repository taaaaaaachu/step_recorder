using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StepRecorder.Core;
using Geometry = StepRecorder.Core.Geometry;

namespace StepRecorder.App;

/// <summary>
/// シークバーの時間軸の拡大縮小。シークバー自体の幅を広げて横にスクロールする。倍率 1 で全体が収まる。
/// minVisible はいちばん拡大したときに見える長さ(秒)。
/// </summary>
sealed class TimelineZoom
{
    readonly SeekBar bar;
    readonly ScrollViewer scroller;
    readonly double minVisible, step;

    public TimelineZoom(SeekBar bar, ScrollViewer scroller, double minVisible, double step)
    {
        (this.bar, this.scroller, this.minVisible, this.step) = (bar, scroller, minVisible, step);
        bar.Follow(scroller);
        scroller.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange == 0 || Scale <= 1) return;
            ApplyWidth();
            bar.Dispatcher.BeginInvoke(ShowPlayhead); // 幅が決まってから
        };
        scroller.PreviewMouseWheel += Wheel;
    }

    public double Scale { get; private set; } = 1;

    double PlayheadX => bar.X(bar.Value);

    public void In() => Set(Scale * step);
    public void Out() => Set(Scale / step);
    public void Fit() => Set(1);

    double Max => Math.Max(1, (bar.Maximum - bar.Minimum) / minVisible);

    /// <summary>短い動画に替わって、倍率が上限を超えていたら収める。</summary>
    public void Limit()
    {
        if (Scale > Max) Set(Max);
    }

    /// <summary>倍率を変える。anchor(見えている範囲での X)の時刻は動かさない。省略時は現在位置、それが見えていなければ中央。</summary>
    public void Set(double scale, double? anchor = null)
    {
        var (offset, view, oldWidth) = (scroller.HorizontalOffset, scroller.ViewportWidth, bar.ActualWidth);
        var head = PlayheadX - offset;
        var at = anchor ?? (head >= 0 && head <= view ? head : view / 2);
        Scale = Math.Clamp(scale, 1, Max);
        ApplyWidth();
        scroller.UpdateLayout();
        scroller.ScrollToHorizontalOffset(Geometry.ZoomScroll(offset, at, oldWidth, bar.ActualWidth, SeekBar.Inset));
        scroller.UpdateLayout(); // 続けて回されても、動かしたあとの位置から計算する
    }

    void ApplyWidth() => bar.Width = Scale > 1 ? scroller.ViewportWidth * Scale : double.NaN;

    /// <summary>現在位置が見える所までスクロールする。</summary>
    public void ShowPlayhead()
    {
        if (Scale > 1) scroller.ScrollToHorizontalOffset(Geometry.ScrollToShow(scroller.HorizontalOffset, scroller.ViewportWidth, PlayheadX));
    }

    /// <summary>Ctrl+ホイールでマウスの位置の時刻を中心に拡大縮小、ホイールだけなら横にスクロールする。</summary>
    void Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (Keyboard.Modifiers == ModifierKeys.Control) Set(Scale * Math.Pow(step, e.Delta / 120.0), e.GetPosition(scroller).X);
        else scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
    }
}

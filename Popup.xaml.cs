using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Inow;

internal record Notice(long Id, string Source, string Title, string Message, byte Category = 0, string Bundle = "", string Subtitle = "");

public partial class Popup : Window
{
    internal const double TextWidth = 402 - 14 * 2 - 15 - 18 - 60;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetStyle(IntPtr hwnd, int index, int style);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Bounds bounds);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct WindowPos {
        public IntPtr Window, After;
        public int X, Y, Width, Height, Flags;
    }

    // Keep the desktop edge fixed in the same native resize, before WPF's
    // deferred SizeChanged notification. All coordinates here are device pixels.
    IntPtr AnchorBottom(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int changing = 0x46, noSize = 1, noMove = 2;
        if (message != changing || !bottom || !placed || Leaving || lParam == IntPtr.Zero) return IntPtr.Zero;
        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
        if ((pos.Flags & noSize) != 0 || !GetWindowRect(hwnd,out var old) ||
            pos.Height <= 0 || pos.Height == old.Bottom - old.Top) return IntPtr.Zero;
        if ((pos.Flags & noMove) != 0) pos.X = old.Left;
        pos.Flags &= ~noMove;
        pos.Y = old.Bottom - pos.Height;
        Marshal.StructureToPtr(pos,lParam,false);
        return IntPtr.Zero;
    }

    readonly DispatcherTimer countdown = new() { Interval = TimeSpan.FromMilliseconds(250) };
    int remaining;
    internal bool Leaving { get; private set; }
    internal bool Moving { get; private set; }
    internal bool ReadyToExpire => remaining == 1 && !Pinned && !IsMouseOver && !Leaving;
    internal Func<bool>? CanExpire;
    bool placed, bottom;
    double homeLeft, edgeOffset, targetTop, fromTop, fromAlpha, placedHeight;
    TimeSpan? started, lastFrame;
    int duration;
    internal bool Pinned { get; private set; }
    internal long Id { get; private set; }
    readonly List<(Notice Item, DateTime Arrived)> members = new();
    internal bool Holds(long id) => members.Any(m => m.Item.Id == id);
    internal bool CanGroup(Notice n, FoldMode mode, int minutes)
    {
        if (mode == FoldMode.Off || Id < 0 || n.Id < 0 || Leaving || Pinned || IsMouseOver || expanded ||
            members.Count >= 30 || DateTime.UtcNow - members[0].Arrived > TimeSpan.FromMinutes(minutes)) return false;
        var key = NotificationGroups.Key(mode, n.Bundle, n.Title, n.Category);
        return key != null && members.All(m => NotificationGroups.Key(mode, m.Item.Bundle, m.Item.Title, m.Item.Category) == key);
    }

    internal EmojiText Body => Front.Body;
    internal EmojiText Heading => Front.Heading;
    internal QuickActions Actions => Front.Actions;
    internal TextBlock Timestamp => Front.Timestamp;
    internal readonly StackMotion FoldMotion = new();
    internal Action? ShareSpace;
    internal double VisibleHeight => Bubble.ActualHeight + Bubble.Margin.Top + Bubble.Margin.Bottom;
    bool expanded;

    void FrontClick(object sender, MouseButtonEventArgs e)
    {
        if (expanded || members.Count < 2 || e.Handled || FoldMotion.Moving) return;
        // ButtonBase handles its own mouse events before they bubble to the card.
        ToggleStack(sender, e);
    }

    void ToggleStack(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (members.Count < 2 || FoldMotion.Moving) return;
        bool animate = IsVisible && SystemParameters.ClientAreaAnimation;
        if (expanded) {
            if (animate) CanvasRoot.MinHeight = CanvasRoot.ActualHeight;
            FoldMotion.Move(false, animate, () => ShowStack(false));
        }
        else {
            ShowStack(true);
            Older.ScrollToTop();
            if (animate) {
                // Allocate the layered HWND once. Only its content unfolds per frame.
                ShareSpace?.Invoke();
                Bubble.Measure(new Size(Width, double.PositiveInfinity));
                double olderHeight = OlderItems.Children.Cast<StackReveal>().Sum(row => row.Child.DesiredSize.Height);
                CanvasRoot.MinHeight = Bubble.Margin.Top + Bubble.Margin.Bottom + TopCard.DesiredSize.Height +
                    GroupTitle.Child.DesiredSize.Height + Math.Min(Older.MaxHeight, olderHeight);
            }
            FoldMotion.Move(true, animate, () => CanvasRoot.MinHeight = 0);
        }
    }

    void ShowStack(bool expand)
    {
        expanded = expand && members.Count > 1;
        if (!expanded) {
            CanvasRoot.MinHeight = 0;
            FoldMotion.Move(false, false);
        }
        bool folded = !expanded && members.Count > 1;
        StackToggle.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        TopCard.Cursor = folded ? Cursors.Hand : null;
        Layers.Count = members.Count;
        GroupName.Value = members[^1].Item.Source;
        Front.SourceLabel.Value = folded ? $"{GroupName.Value} · {members.Count} 条通知" : GroupName.Value;
        GroupTitle.Visibility = Older.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (!expanded || OlderItems.Children.Count != 0) return;
        for (int i = members.Count - 2; i >= 0; i--) {
            var (notice,time) = members[i];
            var face = new ToastFace { Margin = new Thickness(0,9,0,0) };
            var reveal = new StackReveal { Child = face, Floating = true };
            face.FaceContent.SetBinding(OpacityProperty, new Binding(nameof(StackReveal.ContentOpacity)) { Source = reveal });
            reveal.SetBinding(StackReveal.ProgressProperty, new Binding(nameof(StackMotion.Progress)) { Source = FoldMotion });
            OlderItems.Children.Add(reveal);
            face.ShowNotice(notice, time);
        }
    }

    void ShowMember(Notice n, DateTime time)
    {
        Id = n.Id;
        Front.ShowNotice(n, time);
        ArrangeHeader();
        ShowStack(expanded);
    }
    internal void RemoveMember(long id)
    {
        OlderItems.Children.Clear();
        members.RemoveAll(m => m.Item.Id == id);
        if (members.Count == 0) { Depart(); return; }
        if (Id == id) ShowMember(members[^1].Item, members[^1].Arrived);
        else ShowStack(expanded);
    }
    internal Popup(Notice n, int seconds)
    {
        InitializeComponent();
        GroupTitle.SetBinding(StackReveal.ProgressProperty, new Binding(nameof(StackMotion.Progress)) { Source = FoldMotion });
        Layers.SetBinding(StackTail.ProgressProperty, new Binding(nameof(StackMotion.Progress)) { Source = FoldMotion });
        Id = n.Id;
        MouseEnter += (_,_) => RevealActions(true);
        MouseLeave += (_,_) => RevealActions(false);
        SourceInitialized += (_, _) => {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(AnchorBottom);
            // WS_EX_NOACTIVATE and WS_EX_TOOLWINDOW keep the keyboard in the current app.
            SetStyle(hwnd, -20, GetStyle(hwnd, -20) | 0x08000080);
        };
        countdown.Tick += (_, _) => {
            if (Pinned || IsMouseOver || Leaving || remaining == 0 || FoldMotion.Moving) return;
            if (remaining == 1 && CanExpire?.Invoke() == false) return;
            if (--remaining == 0) Depart();
        };
        Closed += (_, _) => { countdown.Stop(); StopMoving(); };
        Loaded += (_, _) => countdown.Start();
        SetNotice(n, seconds);
    }

    internal void SetNotice(Notice n, int seconds)
    {
        OlderItems.Children.Clear();
        if (Leaving) {
            Leaving = false;
            Transition(180);
        }
        remaining = seconds * 4;
        int existing = members.FindIndex(m => m.Item.Id == n.Id);
        if (existing >= 0) {
            members[existing] = (n, members[existing].Arrived);
            if (Id != n.Id) { if (expanded) ShowStack(true); return; }
        } else members.Add((n, DateTime.UtcNow));
        ShowMember(n, members[existing >= 0 ? existing : members.Count - 1].Arrived);
    }

    internal void RevealActions(bool hover)
    {
        void Reveal(UIElement view, bool visible) {
            double to = visible ? 1 : 0;
            double from = view.Opacity;
            view.Opacity = to;
            view.IsHitTestVisible = visible;
            if (IsVisible && SystemParameters.ClientAreaAnimation) view.BeginAnimation(OpacityProperty,Motion.Ease(from,to,145));
        }
        Reveal(Pin, hover || Pinned);
        Reveal(DismissButton, hover);
        Reveal(Timestamp,!hover);
        ArrangeHeader();
    }
    void ArrangeHeader()
    {
        Timestamp.Margin = new Thickness(0,0,Pinned ? 63 : 0,0);
        Front.SourceLabel.Margin = new Thickness(0,0,Pinned ? 104 : 66,0);
    }
    // Move the actual layered window so its shadow and hit area follow the card.
    // New cards join any in-progress shift at the preceding card's current offset.
    internal double Place(double x, double y, bool leftSide, bool atBottom, double offset, bool followStack = false)
    {
        // Releasing a reserved surface must not animate the bottom anchor a second time.
        bool resizedAtBottom = atBottom && placedHeight != CanvasRoot.ActualHeight;
        placedHeight = CanvasRoot.ActualHeight;
        // The group clock already supplies the eased positions. Starting a new movement
        // each frame would make neighbouring notifications lag and overlap the stack.
        if ((followStack || resizedAtBottom) && placed && !Leaving && homeLeft == x && bottom == atBottom && Bubble.Opacity == 1) {
            StopMoving();
            if (Top != y) Top = y;
            targetTop = y;
            return 0;
        }
        if (!placed || homeLeft != x || bottom != atBottom || targetTop != y) {
            if (!placed || bottom != atBottom) Top = y + offset;
            homeLeft = x;
            edgeOffset = leftSide ? -22 : 22;
            bottom = atBottom;
            Bubble.VerticalAlignment = bottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            targetTop = y;
            placed = true;
            Transition(Leaving ? 160 : 200);
        }
        return Top - y;
    }

    internal void Depart()
    {
        if (Leaving) return;
        Leaving = true;
        Transition(160);
    }

    void Transition(int milliseconds)
    {
        fromTop = Top;
        fromAlpha = Bubble.Opacity;
        duration = milliseconds;
        started = lastFrame = null;
        if (!SystemParameters.ClientAreaAnimation || (fromTop == targetTop && fromAlpha == (Leaving ? 0 : 1))) {
            Advance(1);
            return;
        }
        Advance(0);
        if (!Moving) CompositionTarget.Rendering += RenderFrame;
        Moving = true;
    }

    void RenderFrame(object? sender, EventArgs e)
    {
        if (!Moving) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (lastFrame == now) return;
        lastFrame = now;
        started ??= now;
        Advance(Math.Clamp((now - started.Value).TotalMilliseconds / duration, 0, 1));
    }

    void Advance(double progress)
    {
        double alpha = fromAlpha + ((Leaving ? 0 : 1) - fromAlpha) * progress;
        Top = fromTop + (targetTop - fromTop) * progress;
        Left = homeLeft + edgeOffset * (1 - alpha);
        Bubble.Opacity = alpha;
        if (progress < 1) return;
        StopMoving();
        if (Leaving && IsVisible) Close();
    }

    void StopMoving()
    {
        if (Moving) CompositionTarget.Rendering -= RenderFrame;
        Moving = false;
    }
    void Dismiss(object sender, RoutedEventArgs args) => Depart();

    void TogglePin(object sender, RoutedEventArgs args)
    {
        Pinned = !Pinned;
        if (Pinned) PinGlyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "NotificationMeta");
        else PinGlyph.ClearValue(System.Windows.Shapes.Shape.FillProperty);
        RevealActions(IsMouseOver);
        Pin.ToolTip = Pinned ? "取消固定" : "固定这条通知";
    }
}

internal sealed class StackHost
{
    readonly Rect? testArea;
    internal StackHost(Rect? testArea = null) => this.testArea = testArea;
    Rect WorkArea => testArea ?? SystemParameters.WorkArea;
    readonly List<Popup> cards = new();
    readonly List<Notice> waiting = new();
    bool arranging;
    public int Seconds = 8;
    public FoldMode Fold;
    public int FoldMinutes = 5;
    public bool Bottom;
    public bool LeftSide;
    public bool Contains(long id) => cards.Any(c => c.Holds(id) && !c.Leaving) || waiting.Any(n => n.Id == id);

    public void Push(Notice n)
    {
        waiting.RemoveAll(item => item.Id == n.Id);
        var open = cards.Find(c => c.Holds(n.Id))
            ?? cards.FindLast(c => c.CanGroup(n, Fold, FoldMinutes));
        if (open != null) open.SetNotice(n, Seconds);
        else {
            if (waiting.Count >= 30) waiting.RemoveAt(0);
            waiting.Add(n);
        }
        Layout();
    }

    public void Remove(long id)
    {
        waiting.RemoveAll(n => n.Id == id);
        cards.Find(c => c.Holds(id) && !c.Leaving)?.RemoveMember(id);
    }

    public void Clear()
    {
        waiting.Clear();
        foreach (var card in cards.ToArray()) card.Depart();
    }

    public void ClearImmediately()
    {
        waiting.Clear();
        foreach (var card in cards.ToArray()) card.Close();
    }

    public void ClearPhone()
    {
        waiting.RemoveAll(n => n.Id >= 0);
        foreach (var card in cards.Where(c => c.Id >= 0).ToArray()) card.Depart();
    }

    public void Layout()
    {
        if (arranging) return;
        arranging = true;
        try {
            var area = WorkArea;
            int limit = Math.Clamp((int)((area.Height - 28) / 181), 1, 5);
            while (waiting.Count > 0) {
                if (cards.Count >= limit) {
                    // Keep pinned cards until explicitly dismissed.
                    var oldest = cards.FirstOrDefault(c => !c.Pinned);
                    if (oldest == null || cards.Any(c => c.Leaving)) break;
                    oldest.Depart();
                    if (cards.Count >= limit) break;
                }
                var popup = new Popup(waiting[0], Seconds);
                waiting.RemoveAt(0);
                cards.Add(popup);
                // Independent timer callbacks can run out of order after a stack shift.
                popup.CanExpire = () => !cards.Any(c => c.Moving)
                    && cards.FirstOrDefault(c => c.ReadyToExpire) == popup;
                popup.Closed += (_, _) => { cards.Remove(popup); Layout(); };
                popup.ShareSpace = ShareSpace;
                // Window.SizeChanged arrives after the first render of a resized
                // surface. Follow the root layout in the same frame instead.
                popup.CanvasRoot.SizeChanged += (_, _) => Layout();
                popup.Bubble.SizeChanged += (_, _) => {
                    if (popup.FoldMotion.Moving && !arranging && cards.Count > 1) Position(WorkArea, true);
                };
                popup.Left = LeftSide ? area.Left + 4 : area.Right - popup.Width - 4;
                popup.Top = area.Top;
                popup.Bubble.Opacity = 0;
                popup.Show();
                if (popup.Id >= 0) Diagnostics.Log("popup shown");
            }
            ShareSpace();
            foreach (var card in cards) card.UpdateLayout();
            Position(area, cards.Any(c => c.FoldMotion.Moving));
        } finally { arranging = false; }
    }

    void Position(Rect area, bool unfolding)
    {
        double y = Bottom ? area.Bottom : area.Top + 8;
        double offset = 0;
        foreach (var card in cards) {
            offset = card.Place(LeftSide ? area.Left + 4 : area.Right - card.Width - 4,
                Bottom ? y - card.CanvasRoot.ActualHeight : y, LeftSide, Bottom, offset, unfolding);
            y += (Bottom ? -1 : 1) * (card.VisibleHeight - 16);
        }
    }

    void ShareSpace()
    {
        int groups = cards.Count(c => c.Older.Visibility == Visibility.Visible);
        if (groups == 0) return;
        double available = WorkArea.Height - 32 - cards.Sum(c =>
            c.TopCard.ActualHeight + 12 + (c.Older.Visibility == Visibility.Visible ? 40 : c.Layers.ActualHeight));
        foreach (var c in cards)
            if (c.Older.Visibility == Visibility.Visible)
                c.Older.MaxHeight = Math.Clamp(available / groups, 96, 480);
    }
}

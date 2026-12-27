using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// The overflow menu of the built-in media controls: playback speed and picture in picture, as Chrome shows them. An entry is offered only
// when the host says it can do it (IMediaHost.Features), so a host without picture in picture simply has no such row.
public sealed partial class InteractivePage
{
    private static MediaMenuItem[] MediaMenuEntries(HtmlMediaElement m)
    {
        MediaHostFeatures features = m.Offer().Menu;
        var items = new List<MediaMenuItem>(2);
        if ((features & MediaHostFeatures.PlaybackRate) != 0)
        {
            items.Add(MediaMenuItem.PlaybackSpeed);
        }

        if ((features & MediaHostFeatures.PictureInPicture) != 0 && m.IsVideo)
        {
            items.Add(MediaMenuItem.PictureInPicture);
        }

        return [.. items];
    }

    // The overflow button: opens the menu, or closes it. Nothing happens when the host offers no entry.
    private static void ToggleMediaMenu(HtmlMediaElement m, bool keyboard)
    {
        if (m.Menu != MediaMenuKind.None)
        {
            CloseMediaMenu(m);
            return;
        }

        MediaMenuItem[] items = MediaMenuEntries(m);
        if (items.Length == 0)
        {
            return;
        }

        m.MenuItems = items;
        m.Menu = MediaMenuKind.Main;
        m.MenuHover = keyboard ? 0 : -1;
        m.MenuScroll = 0;
        m.Touch();
    }

    private static void CloseMediaMenu(HtmlMediaElement m)
    {
        if (m.Menu != MediaMenuKind.None)
        {
            m.Menu = MediaMenuKind.None;
            m.MenuHover = -1;
            m.Touch();
        }
    }

    // The attribute or the document changed under an open menu: it closes when what it offered is no longer what the element offers.
    private static void CloseStaleMediaMenu(HtmlMediaElement m)
    {
        if (m.Menu != MediaMenuKind.None && !m.MenuItems.AsSpan().SequenceEqual(MediaMenuEntries(m)))
        {
            CloseMediaMenu(m);
        }
    }

    private void AddMediaMenuControls(HtmlMediaElement m, in MediaLayout l, double left, double top, List<MediaControlInfo> list)
    {
        if (m.Menu == MediaMenuKind.None)
        {
            return;
        }

        MediaRect panel = MenuPanelOf(m, l.W, l.H);
        double rowH = MenuRowHeight(m), scroll = m.Menu == MediaMenuKind.Speed ? m.MenuScroll : 0;
        int rows = MenuRowCount(m);
        for (int i = 0; i < rows; i++)
        {
            double y = panel.Y + (i * rowH) - scroll;
            double y0 = Math.Clamp(y, panel.Y, panel.Y + panel.H), y1 = Math.Clamp(y + rowH, panel.Y, panel.Y + panel.H);
            var bounds = new Rect(left + panel.X, top + y0, panel.W, y1 - y0);
            bool focused = m.MenuHover == i;
            if (m.Menu == MediaMenuKind.Speed)
            {
                double rate = MediaMenuLayout.Rates[i];
                list.Add(new MediaControlInfo(MediaControlKind.PlaybackRate, "menuitem", MediaMenuLayout.RateLabel(rate), string.Empty, 0, 0, rate, bounds, focused, false) { Checked = rate == m.PlaybackRate });
            }
            else
            {
                bool speed = m.MenuItems[i] == MediaMenuItem.PlaybackSpeed;
                list.Add(new MediaControlInfo(speed ? MediaControlKind.PlaybackSpeed : MediaControlKind.PictureInPicture, "menuitem", speed ? "Playback speed" : "Picture in picture", string.Empty, 0, 0, 0, bounds, focused, false));
            }
        }
    }

    // PerformMediaControl for the overflow button and the menu's entries: the same steps a press takes, when the element offers them.
    private bool PerformMediaMenu(HtmlMediaElement m, MediaControlKind kind, double value)
    {
        if (!TryMediaBox(m, out MediaLayout l, out _, out _) || !l.HasOverflow)
        {
            return false;
        }

        MediaMenuItem[] items = MediaMenuEntries(m);
        if (kind == MediaControlKind.MoreOptions)
        {
            if (items.Length == 0)
            {
                return false;
            }

            ToggleMediaMenu(m, keyboard: false);
            return true;
        }

        MediaMenuItem wanted = kind == MediaControlKind.PictureInPicture ? MediaMenuItem.PictureInPicture : MediaMenuItem.PlaybackSpeed;
        int row = Array.IndexOf(items, wanted);
        if (row < 0)
        {
            return false;
        }

        if (kind == MediaControlKind.PlaybackRate)
        {
            if (Array.IndexOf(MediaMenuLayout.Rates, value) < 0)
            {
                return false;
            }

            CloseMediaMenu(m);
            m.PlaybackRate = value;
            return true;
        }

        if (kind == MediaControlKind.PictureInPicture)
        {
            Node n = MediaNode(m);
            CloseMediaMenu(m);
            return !n.IsNull && _mediaHost is { } host && host.SetPictureInPicture(n, true);
        }

        m.MenuItems = items;
        m.Menu = MediaMenuKind.Main;
        ActivateMediaMenuRow(m, row, l.W, l.H);
        return true;
    }

    private static int MenuRowCount(HtmlMediaElement m) => m.Menu == MediaMenuKind.Speed ? MediaMenuLayout.Rates.Length : m.MenuItems.Length;

    private static double MenuRowHeight(HtmlMediaElement m) => m.Menu == MediaMenuKind.Speed ? MediaMenuLayout.SpeedRow : MediaMenuLayout.MainRow;

    // A video's list may rise above the element, up to the top of the page.
    private MediaRect MenuPanelOf(HtmlMediaElement m, double w, double h)
    {
        double space = double.PositiveInfinity;
        if (m.IsVideo && TryMediaBox(m, out _, out _, out double top))
        {
            ViewportOffset(out _, out double vy);
            space = top + vy;
        }

        return MediaMenuLayout.Panel(!m.IsVideo, w, h, MenuRowCount(m), MenuRowHeight(m), space);
    }

    // The wheel over an open speed list moves it within its panel (a list taller than the panel scrolls, as Chrome's does).
    private bool TryScrollMediaMenu(in WheelInput input)
    {
        foreach (HtmlMediaElement m in _page.Form.MediaElements)
        {
            if (m.Menu != MediaMenuKind.Speed || !TryMediaBox(m, out MediaLayout l, out double left, out double top))
            {
                continue;
            }

            MediaRect panel = MenuPanelOf(m, l.W, l.H);
            if (!panel.Contains(input.X - left, input.Y - top))
            {
                continue;
            }

            double max = Math.Max(0, (MediaMenuLayout.Rates.Length * MediaMenuLayout.SpeedRow) - panel.H);
            m.MenuScroll = Math.Clamp(m.MenuScroll + ToPixels(input.DeltaY, input.Mode, panel.H), 0, max);
            m.Touch();
            return true;
        }

        return false;
    }

    // Pointer input while a menu is open. Returns true when the menu took it (the controls under it do not see it).
    private bool MediaMenuPointer(HtmlMediaElement m, in PointerInput input, double lx, double ly, double cw, double ch, bool overOverflow)
    {
        MediaRect panel = MenuPanelOf(m, cw, ch);
        double rowH = MenuRowHeight(m);
        bool inside = panel.Contains(lx, ly);
        int row = inside ? (int)Math.Floor((ly - panel.Y + m.MenuScroll) / rowH) : -1;
        if (row >= MenuRowCount(m))
        {
            row = -1;
        }

        switch (input.Action)
        {
            case PointerAction.Move:
                if (m.MenuHover != row && (inside || m.MenuHover >= 0))
                {
                    m.MenuHover = row;
                    m.Touch();
                }

                return false;
            case PointerAction.Down when input.Button == 0:
                if (inside)
                {
                    m.PressWasPart = true;
                    return true;
                }

                if (overOverflow)
                {
                    return false;
                }

                // As in Chrome, a press outside closes the menu and is otherwise an ordinary press: a control takes it, or the page hears it and
                // the click plays or pauses the picture and follows a link around it.
                CloseMediaMenu(m);
                return false;
            case PointerAction.Up when input.Button == 0 && inside:
                if (row >= 0)
                {
                    ActivateMediaMenuRow(m, row, cw, ch);
                }

                return true;
        }

        return false;
    }

    private void ActivateMediaMenuRow(HtmlMediaElement m, int row, double cw, double ch)
    {
        if (m.Menu == MediaMenuKind.Speed)
        {
            m.PlaybackRate = MediaMenuLayout.Rates[row];
            CloseMediaMenu(m);
            return;
        }

        if (row >= m.MenuItems.Length)
        {
            return;
        }

        switch (m.MenuItems[row])
        {
            case MediaMenuItem.PlaybackSpeed:
            {
                m.Menu = MediaMenuKind.Speed;
                int at = Array.IndexOf(MediaMenuLayout.Rates, m.PlaybackRate);
                m.MenuHover = at;
                MediaRect panel = MenuPanelOf(m, cw, ch);
                m.MenuScroll = at < 0 ? 0 : MediaMenuLayout.OpeningScroll(panel, MediaMenuLayout.Rates.Length, MediaMenuLayout.SpeedRow, at, !m.IsVideo);
                m.Touch();
                break;
            }

            case MediaMenuItem.PictureInPicture:
            {
                Node n = MediaNode(m);
                CloseMediaMenu(m);
                if (!n.IsNull && _mediaHost is { } host)
                {
                    _ = host.SetPictureInPicture(n, true);
                }

                break;
            }
        }
    }

    // Keys while a menu is open: arrows move the row, Enter or Space picks it, Escape closes, Left goes back from the speed list.
    private bool MediaMenuKey(HtmlMediaElement m, string key, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!TryMediaBox(m, out MediaLayout l, out _, out _))
        {
            CloseMediaMenu(m);
            return false;
        }

        int rows = MenuRowCount(m);
        switch (key)
        {
            case "Escape":
                CloseMediaMenu(m);
                return true;
            case "Tab":
                CloseMediaMenu(m);
                return false;
            case "ArrowDown" or "ArrowUp":
            {
                int next = m.MenuHover < 0 ? (key == "ArrowDown" ? 0 : rows - 1) : Math.Clamp(m.MenuHover + (key == "ArrowDown" ? 1 : -1), 0, rows - 1);
                m.MenuHover = next;
                if (m.Menu == MediaMenuKind.Speed)
                {
                    m.MenuScroll = MediaMenuLayout.ScrollTo(MenuPanelOf(m, l.W, l.H), rows, MediaMenuLayout.SpeedRow, next, m.MenuScroll);
                }

                m.Touch();
                return true;
            }

            case "ArrowLeft" when m.Menu == MediaMenuKind.Speed:
                m.Menu = MediaMenuKind.Main;
                m.MenuHover = Math.Max(0, Array.IndexOf(m.MenuItems, MediaMenuItem.PlaybackSpeed));
                m.MenuScroll = 0;
                m.Touch();
                return true;
            case "Enter" or " ":
                if (m.MenuHover >= 0)
                {
                    ActivateMediaMenuRow(m, m.MenuHover, l.W, l.H);
                }

                return true;
        }

        // Other keys do nothing to a page that has a menu open.
        return true;
    }
}

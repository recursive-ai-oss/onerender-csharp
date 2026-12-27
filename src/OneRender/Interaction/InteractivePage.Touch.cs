using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Touch Events (W3C Touch Events §4): touchstart, touchmove, touchend and touchcancel, fired at the element a contact started on right after
// the pointer event of the same contact. Canceling touchstart or touchend takes the gesture from the browser: no scrolling, no compatibility
// mouse events and no click follow (Touch Events §4.1; Pointer Events §11.3).
public sealed partial class InteractivePage
{
    private readonly TouchRecord[] _touchAll = new TouchRecord[MaxPointers];
    private readonly TouchRecord[] _touchOnTarget = new TouchRecord[MaxPointers];
    private readonly TouchRecord[] _touchChanged = new TouchRecord[1];
    private int _nextTouchId;

    // Remembers where a touch contact is (and, on its first input, what it started on) for the touch events of the contact.
    private void TrackTouch(PointerSlot? slot, Node target, in PointerInput p)
    {
        if (slot is null || !IsTouch(in p))
        {
            return;
        }

        if (p.Action == PointerAction.Down)
        {
            slot.TouchTarget = target;
            slot.PanBlocked = false;
            slot.TouchCanceled = false;
            slot.Moved = false;
            AssignTouchId(slot);
        }
        else
        {
            double dx = p.X - slot.DownX, dy = p.Y - slot.DownY;
            slot.Moved |= slot.Active && (dx * dx) + (dy * dy) > _io.TouchSlop * _io.TouchSlop;
        }

        slot.TouchX = p.X;
        slot.TouchY = p.Y;
        slot.Width = p.Width > 0 ? p.Width : 1;
        slot.Height = p.Height > 0 ? p.Height : 1;
        slot.Force = p.Pressure > 0 ? p.Pressure : 1;

        // Touch Events §5: rotationAngle is the contact ellipse's angle in degrees, 0 up to (not including) 90 as in Chrome; a pen or touch
        // digitizer's twist maps onto it modulo 90.
        double twist = double.IsFinite(p.Twist) ? p.Twist % 90 : 0;
        slot.Rotation = twist < 0 ? twist + 90 : twist;
    }

    // A touch's identifier is a small integer that stays with its contact until it lifts. Chrome counts from 0 within a touch sequence and
    // starts again once every contact has lifted, so a host sees 0, 1, 2 and then 0 again, whatever the pointer ids are.
    private void AssignTouchId(PointerSlot slot)
    {
        bool others = false;
        for (int i = 0; i < _slotCount; i++)
        {
            PointerSlot s = _slots[i]!;
            if (!ReferenceEquals(s, slot) && s.IsTouch && s.Active)
            {
                others = true;
                break;
            }
        }

        if (!others)
        {
            _nextTouchId = 0;
        }

        slot.TouchId = _nextTouchId++;
    }

    private bool HasListenerAlongPath(Node target, string type)
    {
        if (_events.HasListeners(EventTarget.Window, type) || _events.HasListeners(EventTarget.Of(_page.Document.Root), type))
        {
            return true;
        }

        for (Node n = target; !n.IsNull && n.IsElement; n = n.FlatParent)
        {
            if (_events.HasListeners(EventTarget.Of(n), type))
            {
                return true;
            }
        }

        return false;
    }

    private TouchRecord RecordOf(PointerSlot s, Node target)
    {
        ViewportOffset(out double sx, out double sy);
        return new TouchRecord(s.TouchId, target, s.TouchX, s.TouchY, s.TouchX + sx, s.TouchY + sy, s.TouchX + ScreenOffsetX, s.TouchY + ScreenOffsetY, s.Width / 2, s.Height / 2, s.Rotation, s.Force);
    }

    // Fires one touch event for the contact in the slot; false when a listener canceled it.
    private bool FireTouch(string type, PointerSlot? slot, in PointerInput p)
    {
        if (slot is null || !slot.IsTouch)
        {
            return true;
        }

        Node target = Renode(slot.TouchTarget);
        if (target.IsNull || !HasListenerAlongPath(target, type))
        {
            return true;
        }

        // touches: the contacts still on the surface; the one that lifted or was canceled is only in changedTouches (Touch Events §4.2).
        bool stays = type is "touchstart" or "touchmove";
        int all = 0, onTarget = 0;
        for (int i = 0; i < _slotCount; i++)
        {
            PointerSlot s = _slots[i]!;
            if (!s.IsTouch || !s.Active || (!stays && ReferenceEquals(s, slot)))
            {
                continue;
            }

            Node t = Renode(s.TouchTarget);
            if (t.IsNull)
            {
                continue;
            }

            TouchRecord r = RecordOf(s, t);
            _touchAll[all++] = r;
            if (t.Equals(target))
            {
                _touchOnTarget[onTarget++] = r;
            }
        }

        _touchChanged[0] = RecordOf(slot, target);
        bool cancelable = type != "touchcancel";
        var e = new TouchEvent(type, true, cancelable);
        e.Reset(type, true, cancelable, p.Time);
        e.Fill(_bridge, _touchAll, all, _touchOnTarget, onTarget, _touchChanged, 1, p.Modifiers);
        return _events.Dispatch(e, TargetOf(target));
    }
}

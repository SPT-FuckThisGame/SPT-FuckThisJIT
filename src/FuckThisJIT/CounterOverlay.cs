using UnityEngine;

namespace FuckThisJIT;

/// <summary>
/// The top-left <c>FuckThisJIT done/total</c> counter. IMGUI event rules: everything that decides what is drawn (visibility,
/// text, rect) is derived on the Layout event only and reused unchanged by the other event types of the same frame, so the
/// shown height cannot change between Layout and Repaint.
/// </summary>
internal sealed class CounterOverlay
{
    private const float Margin = 10f;
    private const string Prefix = "FuckThisJIT ";

    private readonly GUIContent _content = new();
    private GUIStyle _style;
    private GUIStyle _shadowStyle;
    private bool _visible;
    private string _text = string.Empty;
    private int _shownDone = -1;
    private int _shownTotal = -1;
    private int _sizedTotal = -1;
    private float _width;
    private float _height;

    /// <summary>Call from <c>OnGUI</c> for every event.</summary>
    internal void OnGUI(bool wanted, int done, int total)
    {
        var current = Event.current;
        if (current.type == EventType.Layout)
        {
            Layout(wanted, done, total);
            return;
        }

        if (!_visible || current.type != EventType.Repaint)
        {
            return;
        }

        var rect = new Rect(Margin, Margin, _width, _height);
        GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), _text, _shadowStyle);
        GUI.Label(rect, _text, _style);
    }

    private void Layout(bool wanted, int done, int total)
    {
        _visible = wanted;
        if (!_visible)
        {
            return;
        }

        EnsureStyles();
        if (done != _shownDone || total != _shownTotal)
        {
            _shownDone = done;
            _shownTotal = total;
            _text = Prefix + done + "/" + total;
        }

        // Width from the widest text of this pass (done == total) so it does not jitter while the counter climbs.
        if (total != _sizedTotal)
        {
            _sizedTotal = total;
            _content.text = Prefix + total + "/" + total;
            var size = _style.CalcSize(_content);
            _width = size.x;
            _height = size.y;
        }
    }

    private void EnsureStyles()
    {
        if (_style != null)
        {
            return;
        }

        _style = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            wordWrap = false,
            alignment = TextAnchor.UpperLeft
        };
        _style.normal.textColor = Color.white;
        _shadowStyle = new GUIStyle(_style);
        _shadowStyle.normal.textColor = Color.black;
    }
}

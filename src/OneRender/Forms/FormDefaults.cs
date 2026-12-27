namespace OneRender.Forms;

/// <summary>
/// The style sheet that gives form controls the look and box model Chrome 156 gives them by default. The values are the controls'
/// computed styles, read back from Chrome with <c>tools/forms/probe.sh</c> (see <c>docs/forms.md</c>); the family's user-agent sheet
/// carries only the HTML rendering section's suggestions. It is applied as a user-origin sheet, so author rules override it.
/// </summary>
internal static class FormDefaults
{
    public const string Css =
        "input,textarea,select,button{font:13.3333px Arial;margin:0;}" +
        // Chrome 156 user agent sheet: text fields show the text cursor, labels the arrow, and a text area can be resized both ways.
        "input,textarea{cursor:text;}input:disabled,textarea:disabled,label{cursor:default;}textarea{resize:both;}" +
        "center,caption{text-align:-webkit-center;}th{text-align:-internal-center;}" +
        // HTML 15.5.2: the user agent sheet's align-content: center centres a button's content only while the button is not a flex or
        // grid container; the engine centres block content itself, so a flex or grid button keeps the initial value and aligns its
        // children by align-items, as a div does.
        "button{align-content:normal;}" +
        // Chrome 156: fields and drop-downs take FieldText, buttons ButtonText (system colors, so they follow the color scheme).
        "input,textarea,select{color:FieldText;}" +
        "button,input:is([type=button i],[type=submit i],[type=reset i]){color:ButtonText;}" +
        "textarea{font-family:monospace;}" +
        // Chrome 156: the fields of a date, time, month, week or local date and time input are set in the monospace face.
        "input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]){font-family:monospace;}" +
        "textarea,select{display:inline-block;}" +
        "input,textarea{box-sizing:content-box;}" +
        "input:is([type=radio i],[type=checkbox i],[type=reset i],[type=button i],[type=submit i],[type=color i],[type=search i]),select,button{box-sizing:border-box;}" +
        "input{padding-block:1px;padding-inline:2px;border:2px inset;border-color:light-dark(#767676,#858585);background-color:Field;}" +
        "input[type=color i]{border:1px solid rgb(0,0,0);background-color:rgb(239,239,239);color:ButtonText;}" +
        "input:is([type=checkbox i],[type=radio i]){padding:0;border:0 none;background-color:transparent;margin:3px 3px 3px 4px;}" +
        "input[type=radio i]{margin:3px 3px 0 5px;}" +
        // Chrome 156 under either scheme: a range computes the field color for its background and #9d968e for its color (so its border-color).
        "input[type=range i]{padding:0;border:0 none;background-color:Field;color:#9d968e;margin:2px;}" +
        "input:is([type=image i],[type=file i]){padding:0;border:0 none;background-color:transparent;}" +
        "input:is([type=button i],[type=submit i],[type=reset i]),button{padding-block:1px;padding-inline:6px;border:2px outset;border-color:ButtonBorder;background-color:ButtonFace;text-align:center;}" +
        "textarea{padding:2px;border:1px solid;border-color:light-dark(#767676,#858585);background-color:Field;overflow:auto;white-space:pre-wrap;}" +
        "textarea[wrap=off i]{white-space:pre;}" +
        "select{padding:0;border:1px solid;border-color:light-dark(#767676,#858585);background-color:ButtonFace;white-space:pre;text-align:start;overflow:clip;}" +
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])){background-color:Field;vertical-align:text-bottom;white-space:nowrap;overflow-x:hidden;overflow-y:scroll;}" +
        // The HTML standard's customizable-select rules in the family sheet (rounded corners, 24 px minimums, hover tints, flex options)
        // are not what a default select looks like in Chrome: put the classic box model back.
        "select{border-radius:0;min-height:auto;min-block-size:auto;min-inline-size:auto;gap:0;block-size:auto;}" +
        "select:enabled:hover,select:enabled:active{background-color:ButtonFace;}" +
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])):enabled:hover{background-color:Field;}" +
        "option{display:block;padding:0 2px 1px;white-space:nowrap;min-width:0;min-height:1.2em;align-items:normal;gap:0;}" +
        "option:enabled:hover,option:enabled:active{background-color:transparent;}" +
        "optgroup{display:block;font-weight:bold;}" +
        // HTML §15.5.14: the optgroup's label is a row of its own above its options, which are indented under it (probe: a list box row is
        // 17 px, an option in a group has 22 px of room before its text).
        "optgroup>option{font-weight:normal;}" +
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])) optgroup::before{content:attr(label);display:block;padding:0 2px 1px;min-height:1.2em;}" +
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])) optgroup>option{padding-left:20px;}" +
        // Chrome 156: controls that are not text show the arrow over their label, not the I-beam of auto over text.
        "button,select,summary,progress,meter,input:is([type=button i],[type=submit i],[type=reset i],[type=checkbox i],[type=radio i],[type=range i],[type=file i]){cursor:default;}" +
        "input[type=image i]{cursor:pointer;}" +
        "progress{display:inline-block;box-sizing:border-box;inline-size:10em;block-size:1em;vertical-align:-0.2em;}" +
        "meter{display:inline-block;box-sizing:border-box;inline-size:5em;block-size:1em;vertical-align:-0.2em;}" +
        "fieldset{border-color:light-dark(#efefef,#bfbfbf);}" +
        "fieldset>legend{width:fit-content;}" +
        // Chrome 156: the focus ring is `outline: -webkit-focus-ring-color auto 1px`; the ring itself is drawn from the palette, but the computed
        // width and color read 1px and rgb(16, 16, 16) (light scheme).
        "*|*:focus-visible{outline:auto 1px light-dark(#101010,#eeeeee);}" +
        "input:is([type=checkbox i],[type=radio i]):focus-visible{outline-offset:2px;}" +
        "button:enabled:hover,input:is([type=button i],[type=submit i],[type=reset i]):enabled:hover{background-color:light-dark(#e5e5e5,#6b6b6b);border-color:light-dark(#4f4f4f,#6b6b6b);}" +
        "button:enabled:active,input:is([type=button i],[type=submit i],[type=reset i]):enabled:active{background-color:light-dark(#f5f5f5,#616161);border-color:light-dark(#464646,#616161);}" +
        // Disabled controls. The dark values are what Chrome 156 paints (opaque faces; its computed styles carry translucent ones).
        "input:disabled,textarea:disabled,select:disabled{color:light-dark(#545454,#aaa);}" +
        "input:disabled:not([type=checkbox i],[type=radio i],[type=range i],[type=file i],[type=image i],[type=button i],[type=submit i],[type=reset i]),textarea:disabled{background-color:light-dark(rgba(239,239,239,.3),#3b3b3b);border-color:light-dark(rgba(118,118,118,.3),#626262);}" +
        "button:disabled,input:is([type=button i],[type=submit i],[type=reset i]):disabled{color:light-dark(rgba(16,16,16,.35),rgba(255,255,255,.3));background-color:light-dark(#eee,#363636);border-color:light-dark(rgba(118,118,118,.3),#363636);}" +
        "select:disabled{color:light-dark(rgba(16,16,16,.38),rgba(255,255,255,.38));background-color:light-dark(rgba(239,239,239,.3),#2e2e2e);border-color:light-dark(rgba(118,118,118,.3),#4a4a4a);}" +
        // A disabled list box keeps the field face (probe: white, #2e2e2e dark) with a fainter border.
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])):disabled{background-color:light-dark(#fff,#2e2e2e);border-color:light-dark(#e2e2e2,#3b3b3b);}" +
        // CSS Color Adjust 1 section 3.1: with forced colors a disabled control is drawn in GrayText (Chrome 156 forced-colors capture): a button's text
        // and border, the border of a field or drop-down, whose text keeps the field's own color.
        "@media (forced-colors:active){button:disabled,input:is([type=button i],[type=submit i],[type=reset i]):disabled{color:GrayText;border-color:GrayText;}" +
        "input:disabled:not([type=checkbox i],[type=radio i],[type=range i],[type=file i],[type=image i],[type=button i],[type=submit i],[type=reset i]),textarea:disabled,select:disabled{color:FieldText;border-color:GrayText;}}";

    /// <summary>
    /// What Chrome for Android changes in the sheet above, read back from an API 35 emulator: a date, time, month, week or datetime-local input
    /// has the 1 px frame and field face of a text field (computed as a 1 px border and the button face, painted as the field's), and its text
    /// is a plain grey when disabled. It follows <see cref="Css"/> as a user-origin sheet.
    /// </summary>
    public const string AndroidCss =
        "input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]){padding-block:1px;padding-inline:2px;border:1px solid;border-color:light-dark(#767676,#858585);background-color:Field;font-family:Arial;}" +
        "input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]):disabled{color:#808080;}" +
        // A check box and a radio button are 16 px on a phone, not 13 (computed width and height in Chrome for Android).
        "input:is([type=checkbox i],[type=radio i]){width:16px;height:16px;}";

    /// <summary>
    /// What Safari on iOS changes in the sheet above, read back from the iOS simulator (light and dark) at font sizes from 9 to 32 px: text
    /// fields and text areas have a light border half a pixel wide and 6 px corners, with the padding the front end sets from the font size
    /// (a quarter of the size above and below and half of it at the sides, rounded down); a search field, button, drop-down, date, time and file button are grey
    /// pills with no border whose height is 20/11 of the font size (a drop-down and a button rounded down, a date field two pixels more); a
    /// submit button is blue; a check box and a radio button are 16 px; progress and meter bars are as high as the font size is.
    /// It follows <see cref="Css"/> as a user-origin sheet.
    /// </summary>
    public const string IosCss =
        "input,textarea,select,button{font-family:system-ui;font-size:11px;letter-spacing:.03em;}" +
        "input:is(:not([type]),[type=text i],[type=password i],[type=email i],[type=number i],[type=url i],[type=tel i]){box-sizing:border-box;}" +
        "input:is(:not([type]),[type=text i],[type=password i],[type=email i],[type=number i],[type=url i],[type=tel i]),textarea{box-sizing:border-box;border:.5px solid light-dark(#e7e7e8,#2a2a2c);border-radius:6px;background-color:light-dark(#fff,#000);}" +
        "input:is(:not([type]),[type=text i],[type=password i],[type=email i],[type=number i],[type=url i],[type=tel i]):disabled,textarea:disabled{color:light-dark(rgba(60,60,67,.3),rgba(235,235,245,.3));background-color:light-dark(#fff,#000);border-color:light-dark(#f3f3f3,#151516);}" +
        "input::placeholder,textarea::placeholder{color:#a9a9a9;}" +
        "input[type=search i],input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]),select,button,input:is([type=button i],[type=reset i]),input[type=submit i]{box-sizing:border-box;border:1px solid transparent;background-clip:padding-box;border-radius:999px;}" +
        "input[type=search i]{text-indent:15px;background-color:light-dark(#eeeeef,#1c1c1e);}" +
        "input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]){font-family:system-ui;height:calc(round(down,calc(20em / 11),1px) + 2px);padding:0 calc(round(down,.5em,1px));background-color:light-dark(#e9e9ea,#262629);}" +
        "select{height:round(down,calc(20em / 11),1px);}" +
        // A list box (multiple, or a size above one) is the same pill: Safari on iOS opens the system list from it.
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])),select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])):enabled:hover{background-color:light-dark(#e9e9ea,#262629);vertical-align:.5px;}" +
        "select:is([multiple]:not([size=\"1\"]),[size]:not([size=\"0\"],[size=\"1\"])):disabled{border-color:transparent;background-color:light-dark(#f6f6f7,#0f0f10);}" +
        "button,input:is([type=button i],[type=reset i]),input[type=submit i]{height:calc(20em / 11);}" +
        "select,button,input:is([type=button i],[type=reset i]){background-color:light-dark(#e9e9ea,#262629);}" +
        "select{padding:0 calc(round(down,.5em,1px) - 2px) 0 calc(round(down,.5em,1px) - 4px);}" +
        "button,input:is([type=button i],[type=reset i]),input[type=submit i]{padding:0 1em;}" +
        "input[type=submit i]{color:#fff;background-color:light-dark(#0088ff,#0091ff);}" +
        "select:enabled:is(:hover,:active),button:enabled:is(:hover,:active),input:is([type=button i],[type=reset i]):enabled:is(:hover,:active){border-color:transparent;background-color:light-dark(#e9e9ea,#262629);}" +
        "input[type=submit i]:enabled:is(:hover,:active){border-color:transparent;background-color:light-dark(#0088ff,#0091ff);}" +
        "input[type=search i]:disabled,input:is([type=date i],[type=time i],[type=datetime-local i],[type=month i],[type=week i]):disabled,select:disabled,button:disabled,input:is([type=button i],[type=reset i]):disabled{border-color:transparent;color:light-dark(rgba(60,60,67,.3),rgba(235,235,245,.3));background-color:light-dark(#f6f6f7,#0f0f10);}" +
        "input[type=submit i]:disabled{border-color:transparent;color:#fff;background-color:light-dark(rgba(0,136,255,.5),rgba(0,145,255,.5));}" +
        // A 20 px control's baseline is 14 px from its top in Safari (the stand-in font's ascent is a pixel smaller): raise it half a pixel so a line holding one is 21.5 px.
        "input:is(:not([type]),[type=text i],[type=password i],[type=email i],[type=number i],[type=url i],[type=tel i],[type=search i],[type=button i],[type=reset i],[type=submit i]),select,button{vertical-align:.5px;}" +
        "input[type=file i]:disabled{color:light-dark(rgba(60,60,67,.3),rgba(235,235,245,.3));}" +
        "input:is([type=checkbox i],[type=radio i]){width:16px;height:16px;margin:3px 3px 3px 2px;vertical-align:-2px;}"
        + "input[type=checkbox i]{border-radius:5px;}"
        + "input[type=radio i]{border-radius:50%;}"
        + "input[type=color i]{padding:3px;border:0;border-radius:50%;vertical-align:-5px;background-color:transparent;background-image:conic-gradient(from 90deg,#f00 0%,#f0f 15%,#a0f 30%,#0af 40%,#0d8 50%,#0f0 62%,#ff0 80%,#f00 100%);}"
        + "input[type=color i]:disabled{opacity:.4;}" +
        // The focus ring: the system blue at half strength, 3 px wide, hugging the control's border edge and its corners; a slider and a color input show none.
        "input:focus-visible,textarea:focus-visible,select:focus-visible,button:focus-visible{outline:3px solid light-dark(rgba(0,136,255,.5),rgba(0,145,255,.5));outline-offset:0;}" +
        "input:is([type=color i],[type=range i]):focus-visible{outline:none;}";
}

using RecursiveAI.OneHtml.Css;

namespace OneRender;

/// <summary>The kinds of pointing device a host has (Media Queries 4 §5.3, <c>any-pointer</c>).</summary>
[Flags]
public enum PointerKinds : byte
{
    /// <summary>No pointing device.</summary>
    None = 0,

    /// <summary>A device of limited accuracy, such as a touchscreen (<c>coarse</c>).</summary>
    Coarse = 1,

    /// <summary>An accurate device, such as a mouse (<c>fine</c>).</summary>
    Fine = 2,
}

/// <summary>
/// The pointing devices a host has, as a set: a machine with a mouse and a touchscreen has both <see cref="PointerKinds.Fine"/> and
/// <see cref="PointerKinds.Coarse"/>, and <c>any-pointer</c> and <c>any-hover</c> describe the whole set (Media Queries 4 §5.3 and §5.4), where
/// <c>pointer</c> and <c>hover</c> describe only the primary device and stay in <see cref="MediaFeatures"/>.
/// </summary>
/// <param name="Pointers">Every kind of pointing device present.</param>
/// <param name="AnyHover">Whether any device can hover over elements.</param>
public sealed record InputDevices(PointerKinds Pointers, bool AnyHover)
{
    /// <summary>A mouse: a fine pointer that hovers.</summary>
    public static InputDevices Mouse { get; } = new(PointerKinds.Fine, true);

    /// <summary>A touchscreen: a coarse pointer that does not hover.</summary>
    public static InputDevices Touch { get; } = new(PointerKinds.Coarse, false);

    /// <summary>A mouse and a touchscreen, as a laptop with a touch display has.</summary>
    public static InputDevices MouseAndTouch { get; } = new(PointerKinds.Fine | PointerKinds.Coarse, true);

    /// <summary>
    /// The set a single-valued <see cref="MediaFeatures"/> describes: its <c>any-pointer</c> and <c>any-hover</c> values.
    /// </summary>
    /// <param name="media">The features.</param>
    /// <returns>The set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="media"/> is null.</exception>
    public static InputDevices From(MediaFeatures media)
    {
        ArgumentNullException.ThrowIfNull(media);
        PointerKinds kinds = media.AnyPointer switch
        {
            PointerCapability.Fine => PointerKinds.Fine,
            PointerCapability.Coarse => PointerKinds.Coarse,
            _ => PointerKinds.None,
        };
        return new InputDevices(kinds, media.AnyHover == HoverCapability.Hover);
    }

    /// <summary>
    /// The features with <c>any-pointer</c> and <c>any-hover</c> answering for this set. OneHtml's <see cref="MediaFeatures"/> holds one value for each, so a set with
    /// both kinds is reported as the most accurate one, <c>fine</c>: <c>(any-pointer: fine)</c> and <c>(any-hover: hover)</c> match as they should, and
    /// <c>(any-pointer: coarse)</c> matches only on a host with no fine device until the features hold sets.
    /// </summary>
    /// <param name="media">The features to start from.</param>
    /// <returns>A copy with the two features set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="media"/> is null.</exception>
    public MediaFeatures ApplyTo(MediaFeatures media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return media with
        {
            AnyPointer = (Pointers & PointerKinds.Fine) != 0 ? PointerCapability.Fine : (Pointers & PointerKinds.Coarse) != 0 ? PointerCapability.Coarse : PointerCapability.None,
            AnyHover = AnyHover ? HoverCapability.Hover : HoverCapability.None,
        };
    }
}

using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>
/// A property the engine reads from the cascade for every element. Its number is found once, so that no read looks the name up again.
/// Keep instances in static fields.
/// </summary>
internal readonly struct CascadeProperty
{
    // -1 reads by name: a name the cascade has no number for, or an alias, whose number is that of the property it stands for.
    private readonly int _id;

    public CascadeProperty(string name)
    {
        Name = name;
        _id = PropertyTable.TryGet(name, out PropertyInfo? info) && PropertyTable.ResolveAlias(info).Name.Equals(name, StringComparison.Ordinal)
            ? PropertyTable.IdOf(name)
            : -1;
    }

    public string Name { get; }

    /// <summary>The cascade's number of the property, or -1 for one that is read by name.</summary>
    public int Id => _id;

    public StyleValue? ValueIn(ComputedStyle style) => _id >= 0 ? style.GetValue(_id) : style.GetValue(Name);

    public string TextIn(ComputedStyle style) => _id >= 0 ? style.GetPropertyValue(_id) : style.GetPropertyValue(Name);

    public string ComputedIn(ComputedStyle style) => _id >= 0 ? style.GetComputedValue(_id) : style.GetComputedValue(Name);

    public SpecifiedValue SpecifiedIn(ComputedStyle style) => _id >= 0 ? style.GetSpecified(_id) : style.GetSpecified(Name);

    public bool IsDeclaredIn(ComputedStyle style) => _id >= 0 ? style.IsDeclared(_id) : style.IsDeclared(Name);
}

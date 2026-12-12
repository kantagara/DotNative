using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Data;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Services;

/// <summary>The current language (en, sr or ru) and the real app's texts for it, from Shared Texts.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, for view models that hold formatted text.</summary>
    public event Action? Changed;

    public string Lang { get; private set; } = "en";

    public string this[string key] => Texts.Get(key, Lang);

    public void Set(string lang)
    {
        if (Lang == lang)
            return;
        Lang = lang;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Lang)));
        Changed?.Invoke();
    }
}

/// <summary>{s:T signIn}: the text for an ARB key, updated when the language changes.</summary>
public sealed class TExtension(string key)
{
    // The reflection binding reads Loc's indexer; keep it from being trimmed away (NativeAOT desktop head).
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Loc))]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Loc is preserved above.")]
    public IBinding ProvideValue() => new Binding($"[{key}]") { Source = Loc.Instance };
}

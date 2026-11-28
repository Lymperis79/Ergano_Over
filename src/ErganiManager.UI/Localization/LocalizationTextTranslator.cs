using System;
using ErganiManager.Core.Interfaces;

namespace ErganiManager.UI.Localization;

/// <summary>Adapts the UI localization catalog for services in Core.</summary>
public sealed class LocalizationTextTranslator : ITextTranslator
{
    private readonly ILocalizationService _localization;
    public LocalizationTextTranslator(ILocalizationService localization) => _localization = localization;
    public string Translate(string english) => _localization["Core." + english];
    public string Format(string englishFormat, params object?[] args)
    {
        var template = Translate(englishFormat);
        try { return string.Format(template, args); }
        catch (FormatException) { return string.Format(englishFormat, args); }
    }
}

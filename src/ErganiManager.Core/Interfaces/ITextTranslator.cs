namespace ErganiManager.Core.Interfaces;

/// <summary>Translates English source strings for user-facing messages.</summary>
public interface ITextTranslator
{
    string Translate(string english);
    string Format(string englishFormat, params object?[] args);
}

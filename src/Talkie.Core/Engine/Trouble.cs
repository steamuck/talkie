namespace Talkie.Engine;

/// <summary>What the engine has to tell the user. The window has the words for it in every language.</summary>
public enum Trouble { None, TooOldProcessor, TooSlow, ModelMissing, ModelBroken, NoSpace, Glossary, Worker }

public sealed class EngineException(Trouble trouble, string detail = "") : Exception($"{trouble}: {detail}")
{
    public Trouble Trouble => trouble;
    public string Detail => detail;
}

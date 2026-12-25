namespace FoodLabel.Retrieval;

public enum Language { English, French }

/// <param name="Reference">条款号，英语和法语相同，例如 "FDR B.01.350(2)"。</param>
/// <param name="Context">标题和表头。只帮助搜索，不能当作引文。</param>
/// <param name="Text">官方原文，一字不改。</param>
public sealed record Passage(
    string Id, Language Language, string Reference, string Context, string Text, string Url, string SourceFile);

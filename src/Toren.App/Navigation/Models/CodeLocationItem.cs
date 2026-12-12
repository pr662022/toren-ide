namespace Toren.App.Navigation.Models;

/// <summary>One row of the references/implementations list.</summary>
/// <param name="Text">The line of code, or the name of the implementing symbol.</param>
/// <param name="Detail">Where it is, for example "Parser.cs:42".</param>
public sealed record CodeLocationItem(string FilePath, int Line, int Column, string Text, string Detail);

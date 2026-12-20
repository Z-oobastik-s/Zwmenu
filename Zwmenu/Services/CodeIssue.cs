namespace Zwmenu.Services;

public sealed record CodeIssue(int Line, int Column, int Length, string Message, bool Error);

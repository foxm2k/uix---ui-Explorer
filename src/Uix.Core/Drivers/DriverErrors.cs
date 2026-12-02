namespace Uix.Core.Drivers;

/// <summary>
/// The element no longer exists (window closed, control removed, process ended, page navigated). Every driver reports it with
/// this type, so the daemon maps it to <c>ElementStale</c> regardless of the technology.
/// </summary>
public sealed class ElementStaleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The target cannot be automated from this process (UIPI: it runs with higher privileges).</summary>
public sealed class ElementAccessDeniedException(string message, Exception? inner = null) : Exception(message, inner);

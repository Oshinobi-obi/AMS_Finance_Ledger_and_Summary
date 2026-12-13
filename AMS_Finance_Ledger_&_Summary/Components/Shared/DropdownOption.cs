namespace AMS_Finance.Components.Shared;

/// One choice in a <see cref="Dropdown{TValue}"/>: what it stands for, the words shown, and optionally
/// a Bootstrap icon (like "bi-paperclip"), a short note on the right (like a count) and a color for the icon.
public sealed record DropdownOption<TValue>(TValue Value, string Text, string? Icon = null, string? Hint = null, DropdownTone Tone = DropdownTone.Plain);

/// The icon's color in a dropdown, matching the rest of the site (the summary cards' green and blue).
public enum DropdownTone { Plain, Navy, Office, Other, Warn, Bad, Muted }

namespace AMS_Finance.Components.Shared;

/// What a message box is showing: work in progress (spinner), done (check), failed (X), or a question.
public enum ModalKind { Working, Success, Failed, Confirm }

/// What wwwroot/js/finance.js sends back after it tries to download a generated Excel file.
public sealed record DownloadResult(bool Ok, string? FileName, string? Message);

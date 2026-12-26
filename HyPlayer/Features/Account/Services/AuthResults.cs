namespace HyPlayer.Features.Account.Services;

public sealed record AuthResult(bool IsSuccess, string? ErrorMessage = null);

public enum SavedLoginStatus
{
    NoSavedSession,
    Succeeded,
    Unreachable,
    Rejected
}

public sealed record SavedLoginResult(SavedLoginStatus Status, string? ErrorMessage = null);

public sealed record AuthDeviceRegisterResult(
    bool IsSuccess,
    string? TemporaryUserId = null,
    string? ErrorMessage = null);

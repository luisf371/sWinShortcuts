using sWinShortcuts.Models;
using sWinShortcuts.Services;

namespace Tests.Fakes;

public sealed class RecordingColorControlService : IColorControlService
{
    public List<AppliedColorProfile> AppliedProfiles { get; } = [];

    public ColorApplyOutcome Outcome { get; set; } = ColorApplyOutcome.Applied;

    // The color worker adds while tests poll; polling readers take the same lock.
    public ColorApplyOutcome Apply(DisplayInfo display, DisplayColorProfile profile)
    {
        var applied = new AppliedColorProfile(
            display,
            new DisplayColorProfile
            {
                DisplayId = profile.DisplayId,
                IsEnabled = profile.IsEnabled,
                Brightness = profile.Brightness,
                Contrast = profile.Contrast,
                Gamma = profile.Gamma,
                DigitalVibrance = profile.DigitalVibrance
            });
        lock (AppliedProfiles) AppliedProfiles.Add(applied);

        return Outcome;
    }
}

public sealed record AppliedColorProfile(DisplayInfo Display, DisplayColorProfile Profile);

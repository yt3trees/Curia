using Avalonia;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.Mac.Services;

public class MacLocalizationService : ILocalizationService
{
    public string CurrentLanguage { get; private set; } = "en";

    public void ApplyLanguage(string language)
    {
        CurrentLanguage = Loc.NormalizeLanguage(language);
        Loc.CurrentLanguage = CurrentLanguage;
        ThemeResources.ApplyStrings(Application.Current!, CurrentLanguage);
        WeakReferenceMessenger.Default.Send(new LanguageChangedMessage(CurrentLanguage));
    }
}

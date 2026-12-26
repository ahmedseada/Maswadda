using System.Text;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Contact card: initials avatar, mailto: / tel: / http(s) links, Copy as vCard and .vcf export.</summary>
public sealed class ContactElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Contact;
    public override string DisplayName => "Contact";
    public override IReadOnlyList<string> OtherNames => ["person", "phone", "email", "address", "vcard", "جهة اتصال", "هاتف"];
    public override string Description => "Contact card with an initials avatar, email / phone / website links, Copy as vCard and .vcf export";
    public override string BadgeText => "CONTACT";
    public override string BadgeColor => "#2563EB";
    public override string IconKey => "IconElementContact";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 60;
    public override Size DefaultSize => new(300, 250);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Contact/ContactElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ContactElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ContactElementCore(new ContactElementData()).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new ContactElementViewModel(this, model, services);
}

/// <summary>
/// Contact view model. Edit mode (<see cref="CanvasItemViewModel.IsEditing"/>) shows one box per field; each box saves when
/// it loses focus and the typed text is kept as typed until then (the core trims it).
/// </summary>
public sealed class ContactElementViewModel : CoreElementViewModel<ContactElementCore>
{
    private string _name = string.Empty;
    private string _role = string.Empty;
    private string _company = string.Empty;
    private string _phone = string.Empty;
    private string _email = string.Empty;
    private string _website = string.Empty;
    private string _notes = string.Empty;

    public ContactElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        OpenEmailCommand = new RelayCommand(() => OpenUri(Shown.EmailUri), () => Shown.EmailUri is not null, ex => Notifications.ReportCrash("Email Contact", ex));
        OpenPhoneCommand = new RelayCommand(() => OpenUri(Shown.PhoneUri), () => Shown.PhoneUri is not null, ex => Notifications.ReportCrash("Call Contact", ex));
        OpenWebsiteCommand = new RelayCommand(() => OpenUri(Shown.WebsiteUri), () => Shown.WebsiteUri is not null, ex => Notifications.ReportCrash("Open Website", ex));
        CopyVCardCommand = new RelayCommand(() => CopyText(Shown.ToVCard(), "vCard"), onError: ex => Notifications.ReportCrash("Copy vCard", ex));
        ExportVcfCommand = new RelayCommand(ExportVcf, onError: ex => Notifications.ReportCrash("Export Contact", ex));

        // Leaving edit mode (Done, Escape, another card) shows the fields as stored (trimmed, one line).
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsEditing))
            {
                if (!IsEditing)
                {
                    OnCoreReloaded();
                }

                OnPropertyChanged(nameof(ShowDetails));
            }
        };
    }

    /// <summary>Opens the mail app (mailto:) for a valid address only.</summary>
    public ICommand OpenEmailCommand { get; }

    /// <summary>Dials (tel:) the digits of the phone number.</summary>
    public ICommand OpenPhoneCommand { get; }

    /// <summary>Opens the website; only http and https links are opened.</summary>
    public ICommand OpenWebsiteCommand { get; }

    public ICommand CopyVCardCommand { get; }

    public ICommand ExportVcfCommand { get; }

    public string Name { get => _name; set => SetField(ref _name, value, (core, v) => core.Name = v); }
    public string Role { get => _role; set => SetField(ref _role, value, (core, v) => core.Role = v); }
    public string Company { get => _company; set => SetField(ref _company, value, (core, v) => core.Company = v); }
    public string Phone { get => _phone; set => SetField(ref _phone, value, (core, v) => core.Phone = v); }
    public string Email { get => _email; set => SetField(ref _email, value, (core, v) => core.Email = v); }
    public string Website { get => _website; set => SetField(ref _website, value, (core, v) => core.Website = v); }
    public string Notes { get => _notes; set => SetField(ref _notes, value, (core, v) => core.Notes = v); }

    /// <summary>The contact with its variables filled in: what is drawn, opened and exported.</summary>
    private ContactElementCore Shown
    {
        get
        {
            ContactElementCore core = ElementCore;
            if (!new[] { core.Name, core.Role, core.Company, core.Phone, core.Email, core.Website, core.Notes }.Any(PadVariables.MayUse))
            {
                return core;
            }

            ContactElementCore filled = ContactElementCore.Load(core.Save());
            (filled.Name, filled.Role, filled.Company) = (Filled(core.Name), Filled(core.Role), Filled(core.Company));
            (filled.Phone, filled.Email, filled.Website, filled.Notes) = (Filled(core.Phone), Filled(core.Email), Filled(core.Website), Filled(core.Notes));
            return filled;
        }
    }

    protected override void OnVariablesChanged() => NotifyDerived();

    public string DisplayName => string.IsNullOrWhiteSpace(ElementCore.Name) ? "Unnamed contact" : ElementCore.Name;

    public string Subtitle => ElementCore.Subtitle;

    public bool HasSubtitle => Subtitle.Length > 0;

    public string Initials => Shown.Initials;

    public string AvatarColor => ElementCore.AvatarColor;

    public string AvatarForeground => ElementCore.AvatarForeground;

    public bool HasPhone => !string.IsNullOrWhiteSpace(ElementCore.Phone);
    public bool HasEmail => !string.IsNullOrWhiteSpace(ElementCore.Email);
    public bool HasWebsite => !string.IsNullOrWhiteSpace(ElementCore.Website);
    public bool HasNotes => !string.IsNullOrWhiteSpace(ElementCore.Notes);

    /// <summary>The website as it will open (https:// added when missing), or null when it is not an http(s) link.</summary>
    public string? WebsiteLink => Shown.WebsiteUri?.AbsoluteUri;

    public string? EmailProblem => HasEmail && Shown.EmailUri is null ? "Not a valid email address" : null;
    public string? PhoneProblem => HasPhone && Shown.PhoneUri is null ? "No digits to dial" : null;
    public string? WebsiteProblem => HasWebsite && Shown.WebsiteUri is null ? "Only http and https links can open" : null;

    public bool ShowDetails => !IsEditing;

    /// <summary>Double-click edits the contact.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        new("card.edit", "Edit Contact", StartEditingCommand);

    protected override void OnCoreReloaded()
    {
        ContactElementCore core = ElementCore;
        _name = core.Name;
        _role = core.Role;
        _company = core.Company;
        _phone = core.Phone;
        _email = core.Email;
        _website = core.Website;
        _notes = core.Notes;
        Notify(nameof(Name), nameof(Role), nameof(Company), nameof(Phone), nameof(Email), nameof(Website), nameof(Notes));
        NotifyDerived();
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => TidyCore(ContactElementCore.Load(text), text, core =>
    {
        core.Tidy();
        return null;
    });

    protected override string ContentName => "its contact details";

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("card.edit", IsEditing ? "Done Editing" : "Edit Contact", IsEditing ? DoneEditingCommand : StartEditingCommand)
        {
            Group = ActionGroups.Open, Order = 10, Placement = Menus, IconKey = "IconEdit"
        });
        actions.Add(new ActionDescriptor("contact.copyVCard", "Copy as vCard", CopyVCardCommand) { Group = ActionGroups.Element, Order = 0, Placement = Menus, ToolTip = "Copy a vCard 3.0 that phones and mail apps import" });
        actions.Add(new ActionDescriptor("contact.exportVcf", "Export .vcf…", ExportVcfCommand) { Group = ActionGroups.Element, Order = 10, Placement = Menus, ToolTip = "Save the contact as a .vcf file" });
        if (Shown.EmailUri is not null)
        {
            actions.Add(new ActionDescriptor("contact.email", "Send Email", OpenEmailCommand) { Group = ActionGroups.Element, Order = 20, Placement = Menus, ToolTip = Shown.EmailUri.AbsoluteUri });
        }

        if (Shown.PhoneUri is not null)
        {
            actions.Add(new ActionDescriptor("contact.call", "Call", OpenPhoneCommand) { Group = ActionGroups.Element, Order = 30, Placement = Menus, ToolTip = Shown.PhoneUri.AbsoluteUri });
        }

        if (Shown.WebsiteUri is not null)
        {
            actions.Add(new ActionDescriptor("contact.website", "Open Website", OpenWebsiteCommand) { Group = ActionGroups.Element, Order = 40, Placement = Menus, ToolTip = Shown.WebsiteUri.AbsoluteUri });
        }
    }

    private void SetField(ref string field, string? value, Action<ContactElementCore, string> write, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        string text = value ?? string.Empty;
        if (field == text)
        {
            return;
        }

        field = text;
        write(ElementCore, text);
        OnPropertyChanged(propertyName);
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        Notify(nameof(DisplayName), nameof(Subtitle), nameof(HasSubtitle), nameof(Initials), nameof(AvatarColor), nameof(AvatarForeground),
            nameof(HasPhone), nameof(HasEmail), nameof(HasWebsite), nameof(HasNotes), nameof(WebsiteLink),
            nameof(EmailProblem), nameof(PhoneProblem), nameof(WebsiteProblem), nameof(ShowDetails));
        RaiseCanExecute(OpenEmailCommand, OpenPhoneCommand, OpenWebsiteCommand);
    }

    private void ExportVcf() =>
        _ = SaveFileAsync(new UTF8Encoding(false).GetBytes(Shown.ToVCard()), "Export contact", "vCard (*.vcf)|*.vcf", ElementCore.SuggestedFileName(), "Contact");
}

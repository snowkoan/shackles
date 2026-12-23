using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Shackles.App.Controls;
using Shackles.App.Infrastructure;
using Shackles.App.Models;
using Shackles.AppContainers;

namespace Shackles.App.Views;

public sealed partial class AppContainerWorkspaceView : UserControl, IDisposable
{
    private const int MaximumCapabilityNameLength = 256;
    private readonly ObservableCollection<AppContainerSandboxCard> _cards = [];
    private readonly Func<AppContainerManager> _managerFactory;
    private readonly Func<string, MessageBoxImage, bool> _confirmSandboxClose;
    private readonly Action<IReadOnlyList<string>> _reportCleanupWarnings;
    private readonly Action<IReadOnlyList<string>> _reportIdleCleanupWarnings;
    private AppContainerManager? _manager;
    private Task? _initializationTask;
    private AppContainerSandboxCard? _loadedCard;
    private bool _isReady;
    private bool _isBusy;
    private bool _hasPreparedInitialDisplay;
    private bool _disposed;

    public AppContainerWorkspaceView() : this(static () => new AppContainerManager())
    {
    }

    internal AppContainerWorkspaceView(
        Func<AppContainerManager> managerFactory,
        Func<string, MessageBoxImage, bool>? confirmSandboxClose = null,
        Action<IReadOnlyList<string>>? reportCleanupWarnings = null,
        Action<IReadOnlyList<string>>? reportIdleCleanupWarnings = null)
    {
        ArgumentNullException.ThrowIfNull(managerFactory);
        _managerFactory = managerFactory;
        _confirmSandboxClose = confirmSandboxClose ?? ((question, image) => MessageBox.Show(
            Window.GetWindow(this), question, "Close AppContainer sandbox",
            MessageBoxButton.YesNo, image, MessageBoxResult.No) == MessageBoxResult.Yes);
        _reportCleanupWarnings = reportCleanupWarnings ?? (warnings => MessageBox.Show(
            Window.GetWindow(this), string.Join(Environment.NewLine + Environment.NewLine, warnings),
            "Sandbox closed with incomplete cleanup", MessageBoxButton.OK, MessageBoxImage.Warning));
        _reportIdleCleanupWarnings = reportIdleCleanupWarnings ?? (warnings => MessageBox.Show(
            Window.GetWindow(this), string.Join(Environment.NewLine + Environment.NewLine, warnings),
            "Automatic sandbox cleanup was incomplete", MessageBoxButton.OK, MessageBoxImage.Warning));
        InitializeComponent();
        SandboxList.ItemsSource = _cards;
        BrokeredFileSystemRadio.IsEnabled = false;
        BfsSupportText.Text = "Support will be checked when this workspace opens.";
        _isReady = true;
        UpdateEmptyStates();
        SetBusy(false);
    }

    public bool IsBusy => _isBusy;

    public int ActiveSandboxCount => _cards.Count(card => card.IsActive);

    public int TrackedLaunchCount => _cards
        .Where(card => card.Sandbox is not null)
        .Sum(card => card.Sandbox!.GetSnapshot().ProcessIds.Count);

    public bool CanHaveUntrackedDescendants => _cards.Any(
        card => card.IsActive && card.Draft.AllowChildren);

    public IReadOnlyList<string> ActiveSandboxNames => _cards
        .Where(card => card.IsActive)
        .Select(card => card.DisplayName)
        .ToArray();

    public void PrepareForDisplay()
    {
        if (_hasPreparedInitialDisplay)
        {
            return;
        }

        _hasPreparedInitialDisplay = true;
        SandboxEditorScrollViewer.ScrollToTop();
        SandboxSummaryScrollViewer.ScrollToTop();
        _ = InitializeAsync();
    }

    internal Task InitializeAsync() => _manager is not null ? Task.CompletedTask :
        _initializationTask is { IsCompleted: false } pending ? pending :
        _initializationTask = InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        SetBusy(true);
        ShowNotice("Loading AppContainer support and recovering previous sandbox cleanup…");
        try
        {
            var manager = await Task.Run(_managerFactory).ConfigureAwait(true);
            if (_disposed)
            {
                await Task.Run(manager.Dispose).ConfigureAwait(true);
                return;
            }

            _manager = manager;
            ConfigureBrokeredFileSystemSurface();
            var recovery = manager.RecoveryResult;
            if (recovery.RecoveredSessionCount > 0 || recovery.Warnings.Count > 0)
            {
                var parts = new List<string>();
                if (recovery.RecoveredSessionCount > 0)
                {
                    parts.Add(
                        $"Recovered {recovery.RecoveredSessionCount} stale sandbox " +
                        $"session{(recovery.RecoveredSessionCount == 1 ? string.Empty : "s")}.");
                }

                parts.AddRange(recovery.Warnings);
                ShowNotice(string.Join(Environment.NewLine, parts));
            }
            else { ShowNotice("AppContainer is ready. Start a draft to configure a sandbox."); }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!_disposed) { ShowNotice($"AppContainer initialization failed: {exception.Message}"); }
            _initializationTask = null;
            _hasPreparedInitialDisplay = false;
        }
        finally
        {
            if (!_disposed) { SetBusy(false); }
        }
    }

    private void NewSandbox_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _manager is null)
        {
            return;
        }

        var existingDraft = _cards.FirstOrDefault(card => !card.IsActive);
        if (existingDraft is not null)
        {
            SandboxList.SelectedItem = existingDraft;
            ShowNotice(
                "The existing draft is selected. Finish or discard it before starting another draft.");
            return;
        }

        var card = new AppContainerSandboxCard(GetNextSandboxName());
        _cards.Add(card);
        SandboxList.SelectedItem = card;
        UpdateEmptyStates();
        ShowNotice(
            "Draft started. No Windows profile, SID, host grant, or process exists yet.");
    }

    private string GetNextSandboxName()
    {
        var index = 1;
        var existingNames = _cards
            .Select(card => card.DisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (existingNames.Contains($"Sandbox {index}"))
        {
            index++;
        }

        return $"Sandbox {index}";
    }

    private void SandboxList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!_isReady)
        {
            return;
        }

        LoadSelectedCard();
    }

    private void Workspace_PreviewKeyDown(object sender, KeyEventArgs e) =>
        _ = SandboxList.HandleWorkspaceKeyDown(e);

    private async void SandboxList_CloseRequested(
        object? sender,
        InstanceTabCloseRequestedEventArgs e)
    {
        if (e.Item is AppContainerSandboxCard card)
        {
            await CloseSandboxAsync(card).ConfigureAwait(true);
        }
    }

    private void LoadSelectedCard()
    {
        _loadedCard = SandboxList.SelectedItem as AppContainerSandboxCard;
        UpdateEmptyStates();
        if (_loadedCard is null)
        {
            return;
        }

        _isReady = false;
        try
        {
            _loadedCard.Refresh();
            var draft = _loadedCard.Draft;
            SandboxNameTextBox.Text = draft.Name;
            StandardIsolationRadio.IsChecked = !draft.UseLowPrivilege;
            LpacIsolationRadio.IsChecked = draft.UseLowPrivilege;
            FileSystemAclRadio.IsChecked = draft.FileSystemPolicyBackend ==
                AppContainerFileSystemPolicyBackend.AccessControlLists;
            BrokeredFileSystemRadio.IsChecked = draft.FileSystemPolicyBackend ==
                AppContainerFileSystemPolicyBackend.BrokeredFileSystem;
            AllowChildrenCheckBox.IsChecked = draft.AllowChildren;
            MinimalEnvironmentCheckBox.IsChecked = draft.UseMinimalEnvironment;
            ExecutablePathTextBox.Text = draft.ExecutablePath;
            ArgumentsTextBox.Text = draft.Arguments;
            WorkingDirectoryTextBox.Text = draft.WorkingDirectory;
            IncludeTargetAccessCheckBox.IsChecked = draft.IncludeTargetAccess;
            InternetClientCheckBox.IsChecked = draft.InternetClient;
            InternetServerCheckBox.IsChecked = draft.InternetServer;
            PrivateNetworkCheckBox.IsChecked = draft.PrivateNetwork;
            NetworkCredentialsCheckBox.IsChecked = draft.NetworkCredentials;
            PicturesLibraryCheckBox.IsChecked = draft.PicturesLibrary;
            VideosLibraryCheckBox.IsChecked = draft.VideosLibrary;
            MusicLibraryCheckBox.IsChecked = draft.MusicLibrary;
            RemovableStorageCheckBox.IsChecked = draft.RemovableStorage;
            CustomCapabilitiesTextBox.Text = draft.CustomCapabilities;
            FileSystemPathTextBox.Clear();
            FileSystemAccessComboBox.SelectedIndex = 0;
            FileGrantList.ItemsSource = draft.FileGrants;
            RegistryGrantList.ItemsSource = draft.RegistryGrants;
            RegistryAccessComboBox.SelectedIndex = 0;
            RegistryViewComboBox.SelectedIndex = 0;
            RegistryKeyTextBox.Clear();
        }
        finally
        {
            _isReady = true;
        }

        var active = _loadedCard.IsActive;
        PolicyControlsPanel.IsEnabled = !active && !_isBusy;
        SharedAccessTabs.IsEnabled = !active && !_isBusy;
        ResetDraftButton.IsEnabled = !active && !_isBusy;
        EditorStateBadgeText.Text = _loadedCard.StateBadge;
        SandboxIdentityText.Text = active
            ? _loadedCard.Sandbox!.Sid
            : "SID allocated on first launch";
        SandboxIdentityText.ToolTip = SandboxIdentityText.Text;
        CreateAndLaunchButton.Content = active
            ? "_Launch in sandbox"
            : "_Create sandbox and launch";
        CloseSandboxButton.Content = _loadedCard.NeedsCleanup
            ? "_Retry cleanup"
            : active ? "_Close sandbox" : "_Discard draft";
        RefreshPreview();
        SetBusy(_isBusy);
    }

    private void SaveControlsToDraft()
    {
        if (_loadedCard is null)
        {
            return;
        }

        var draft = _loadedCard.Draft;
        draft.ExecutablePath = ExecutablePathTextBox.Text.Trim();
        draft.Arguments = ArgumentsTextBox.Text;
        draft.WorkingDirectory = WorkingDirectoryTextBox.Text.Trim();
        draft.IncludeTargetAccess = IncludeTargetAccessCheckBox.IsChecked == true;
        if (_loadedCard.IsActive)
        {
            return;
        }

        draft.Name = SandboxNameTextBox.Text;
        draft.UseLowPrivilege = LpacIsolationRadio.IsChecked == true;
        draft.FileSystemPolicyBackend =
            BrokeredFileSystemRadio.IsChecked == true
                ? AppContainerFileSystemPolicyBackend.BrokeredFileSystem
                : AppContainerFileSystemPolicyBackend.AccessControlLists;
        draft.AllowChildren = AllowChildrenCheckBox.IsChecked == true;
        draft.UseMinimalEnvironment = MinimalEnvironmentCheckBox.IsChecked == true;
        draft.InternetClient = InternetClientCheckBox.IsChecked == true;
        draft.InternetServer = InternetServerCheckBox.IsChecked == true;
        draft.PrivateNetwork = PrivateNetworkCheckBox.IsChecked == true;
        draft.NetworkCredentials = NetworkCredentialsCheckBox.IsChecked == true;
        draft.PicturesLibrary = PicturesLibraryCheckBox.IsChecked == true;
        draft.VideosLibrary = VideosLibraryCheckBox.IsChecked == true;
        draft.MusicLibrary = MusicLibraryCheckBox.IsChecked == true;
        draft.RemovableStorage = RemovableStorageCheckBox.IsChecked == true;
        draft.CustomCapabilities = CustomCapabilitiesTextBox.Text;
    }

    private void RefreshPreview()
    {
        if (!_isReady || _loadedCard is null)
        {
            return;
        }

        SaveControlsToDraft();
        _loadedCard.Refresh();

        var draft = _loadedCard.Draft;
        var displayName = _loadedCard.IsActive
            ? _loadedCard.DisplayName
            : string.IsNullOrWhiteSpace(draft.Name)
                ? "Untitled sandbox"
                : draft.Name.Trim();
        SandboxHeaderNameText.Text = displayName;
        NameSummaryText.Text = displayName;
        LifetimeSummaryText.Text = "Until closed or Shackles exits";
        IsolationSummaryText.Text = draft.UseLowPrivilege
            ? "Strict (LPAC)"
            : "Standard";
        ChildrenSummaryText.Text = draft.AllowChildren
            ? "Allowed; descendants are not tracked"
            : "Blocked";

        var network = new List<string>();
        if (draft.InternetClient)
        {
            network.Add("Internet client");
        }

        if (draft.InternetServer)
        {
            network.Add("Internet client/server");
        }

        if (draft.PrivateNetwork)
        {
            network.Add("Private networks");
        }

        NetworkSummaryText.Text = network.Count == 0
            ? "None"
            : string.Join(", ", network);
        CredentialsSummaryText.Text = draft.NetworkCredentials
            ? "Windows credentials allowed on network resources"
            : "Not available to sandbox members";
        var capabilityParts = new List<string>();
        if (draft.CuratedCapabilityCount > 0)
        {
            capabilityParts.Add($"{draft.CuratedCapabilityCount} curated");
        }

        var customCapabilityCount = draft.CustomCapabilityNames.Count;
        if (customCapabilityCount > 0)
        {
            capabilityParts.Add($"{customCapabilityCount} custom");
        }

        CapabilitiesSummaryText.Text = capabilityParts.Count == 0
            ? "None"
            : string.Join(", ", capabilityParts);

        var snapshot = _loadedCard.Snapshot;
        var fileSystemBackend = snapshot?.Options.FileSystemPolicyBackend ??
                                draft.FileSystemPolicyBackend;
        UpdateFileSystemPolicyText(fileSystemBackend);
        var fileCount = draft.FileGrants.Count;
        var fileSummary = fileSystemBackend ==
                          AppContainerFileSystemPolicyBackend.BrokeredFileSystem
            ? fileCount == 0
                ? "No explicit BFS path rules"
                : $"{fileCount} brokered path rule" +
                  (fileCount == 1 ? string.Empty : "s")
            : fileCount == 0
                ? "No explicit file ACL grants"
                : $"{fileCount} temporary file ACL grant" +
                  (fileCount == 1 ? string.Empty : "s");
        if (draft.IncludeTargetAccess)
        {
            fileSummary += "; executable folder may also receive one";
        }

        if (fileSystemBackend ==
            AppContainerFileSystemPolicyBackend.BrokeredFileSystem)
        {
            fileSummary += "; file ACLs unchanged";
        }

        var registryCount = draft.RegistryGrants.Count;
        var registrySummary = registryCount == 0
            ? "No registry ACL grants"
            : $"{registryCount} temporary registry ACL grant" +
              (registryCount == 1 ? string.Empty : "s");
        HostChangesSummaryText.Text = fileSummary + ". " + registrySummary + ".";

        var processIds = snapshot?.ProcessIds ?? Array.Empty<int>();
        MemberCountSummaryText.Text = processIds.Count.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        MemberProcessList.ItemsSource = processIds
            .Select(processId => $"PID {processId}")
            .ToArray();
        CleanupSummaryText.Text =
            "When Shackles exits or you close this sandbox, Shackles terminates tracked launches, " +
            (fileSystemBackend ==
             AppContainerFileSystemPolicyBackend.BrokeredFileSystem
                ? "clears the brokered file policy, removes registry grants, "
                : "removes tracked ACL grants, ") +
            "and deletes the generated profile." +
            (draft.AllowChildren
                ? " Descendants are not tracked and may continue running."
                : string.Empty);
    }

    private void ConfigureBrokeredFileSystemSurface()
    {
        var support = _manager!.BrokeredFileSystemSupport;
        BrokeredFileSystemRadio.IsEnabled = support.IsAvailable;
        BrokeredFileSystemRadio.ToolTip = support.Summary;
        BfsSupportText.Text = support.Summary +
            (support.Warnings.Count == 0
                ? string.Empty
                : " " + string.Join(" ", support.Warnings));
    }

    private void UpdateFileSystemPolicyText(
        AppContainerFileSystemPolicyBackend backend)
    {
        if (backend ==
            AppContainerFileSystemPolicyBackend.BrokeredFileSystem)
        {
            FileSystemPolicyHeadingText.Text =
                "Brokered File System path rules (experimental)";
            FileSystemPolicyDescriptionText.Text =
                "Shackles asks the OS-shipped bfscfg.exe to associate each path " +
                "with this AppContainer profile. A folder rule is requested for " +
                "its descendants. Policy is cleared when the final directly " +
                "tracked process exits and reapplied for a later launch.";
            FileSystemPolicyRequirementText.Text =
                "The path must already exist. BFS does not change its ACL. Tool " +
                "presence is not a support contract, and Windows may reject or " +
                "stall an operation.";
            return;
        }

        FileSystemPolicyHeadingText.Text =
            "Temporary file-system ACL grants";
        FileSystemPolicyDescriptionText.Text =
            "When the sandbox is created, Shackles adds an explicit allow entry " +
            "for its SID. A folder entry applies to that folder and inherits to " +
            "child files and folders. The entry is removed when the final " +
            "directly tracked process exits and reapplied for a later launch.";
        FileSystemPolicyRequirementText.Text =
            "The path must already exist, and Shackles must have permission to " +
            "change its ACL. Content write access alone is not sufficient.";
    }

    private void Preview_Changed(object sender, RoutedEventArgs e) =>
        RefreshPreview();

    private void BrowseExecutable_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = _loadedCard?.IsActive == true
                ? $"Choose a process for {_loadedCard.DisplayName}"
                : "Choose the first process for this sandbox",
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        ExecutablePathTextBox.Text = dialog.FileName;

        ShowNotice(
            _loadedCard?.IsActive == true
                ? "Ready to launch another member into the selected sandbox."
                : "The executable is part of this draft. Nothing has been launched.");
    }

    private void BrowseWorkingDirectory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the process working directory",
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            WorkingDirectoryTextBox.Text = dialog.FolderName;
        }
    }

    private void BrowseFileGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _loadedCard.IsActive)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Choose a file to make available to the sandbox",
            Filter = "All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            FileSystemPathTextBox.Text = dialog.FileName;
            FileSystemPathTextBox.Focus();
        }
    }

    private void BrowseFolderGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _loadedCard.IsActive)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to make available to the sandbox",
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            FileSystemPathTextBox.Text = dialog.FolderName;
            FileSystemPathTextBox.Focus();
        }
    }

    private void AddFileSystemGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _loadedCard.IsActive)
        {
            return;
        }

        var path = PathInput.Clean(FileSystemPathTextBox.Text);
        if (path.Length == 0)
        {
            ShowNotice("Enter an existing file or folder path.");
            FileSystemPathTextBox.Focus();
            return;
        }

        string fullPath;
        try
        {
            fullPath = PathInput.NormalizeFullPath(path);
        }
        catch (Exception exception)
        {
            ShowNotice($"The host path is invalid: {exception.Message}");
            FileSystemPathTextBox.Focus();
            return;
        }

        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            ShowNotice("The file or folder does not exist.");
            FileSystemPathTextBox.Focus();
            return;
        }

        if (_loadedCard.Draft.FileGrants.Any(item =>
                string.Equals(
                    item.Path,
                    fullPath,
                    StringComparison.OrdinalIgnoreCase)))
        {
            ShowNotice("That host path is already in this sandbox draft.");
            return;
        }

        _loadedCard.Draft.FileGrants.Add(
            new AppContainerFileGrantDraft(
                fullPath,
                isDirectory,
                Math.Max(0, FileSystemAccessComboBox.SelectedIndex)));
        FileSystemPathTextBox.Clear();
        RefreshPreview();
        ShowNotice(
            _loadedCard.Draft.FileSystemPolicyBackend ==
            AppContainerFileSystemPolicyBackend.BrokeredFileSystem
                ? "Pending BFS path rule added. The host ACL was not changed."
                : "Pending file-system ACL grant added. Host permissions do not " +
                  "change until the sandbox is created.");
    }

    private void RemoveFileGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null ||
            sender is not Button
            {
                Tag: AppContainerFileGrantDraft grant
            })
        {
            return;
        }

        _loadedCard.Draft.FileGrants.Remove(grant);
        RefreshPreview();
    }

    private void AddRegistryGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _loadedCard.IsActive)
        {
            return;
        }

        var path = PathInput.Clean(RegistryKeyTextBox.Text);
        if (path.Length == 0)
        {
            ShowNotice(
                "Enter a registry key path such as HKCU\\Software\\Contoso.");
            RegistryKeyTextBox.Focus();
            return;
        }

        var accessIndex = Math.Max(0, RegistryAccessComboBox.SelectedIndex);
        var viewIndex = Math.Max(0, RegistryViewComboBox.SelectedIndex);
        string canonicalPath;
        try
        {
            canonicalPath = AppContainerManager.ValidateRegistryGrant(
                BuildRegistryGrant(path, accessIndex, viewIndex)).KeyPath;
        }
        catch (AppContainerException exception) when (exception.NativeErrorCode == 2)
        {
            ShowNotice("That registry key does not exist in the selected registry view.");
            RegistryKeyTextBox.Focus();
            return;
        }
        catch (Exception exception) when (exception is ArgumentException or AppContainerException)
        {
            ShowNotice($"That registry key cannot be granted: {exception.Message}");
            RegistryKeyTextBox.Focus();
            return;
        }

        if (_loadedCard.Draft.RegistryGrants.Any(item =>
                string.Equals(
                    item.Path,
                    canonicalPath,
                    StringComparison.OrdinalIgnoreCase) &&
                item.ViewIndex == viewIndex))
        {
            ShowNotice("That registry key and view are already in this draft.");
            return;
        }

        _loadedCard.Draft.RegistryGrants.Add(
            new AppContainerRegistryGrantDraft(
                canonicalPath,
                accessIndex,
                viewIndex));
        RegistryKeyTextBox.Clear();
        RefreshPreview();
        ShowNotice(
            "Pending registry ACL grant added. Host permissions do not change until the sandbox is created.");
    }

    private void RemoveRegistryGrant_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null ||
            sender is not Button
            {
                Tag: AppContainerRegistryGrantDraft grant
            })
        {
            return;
        }

        _loadedCard.Draft.RegistryGrants.Remove(grant);
        RefreshPreview();
    }

    private void ResetDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _loadedCard.IsActive || _isBusy)
        {
            return;
        }

        var name = _loadedCard.Draft.Name;
        _loadedCard.Draft.Reset(
            string.IsNullOrWhiteSpace(name) ? GetNextSandboxName() : name);
        LoadSelectedCard();
        ShowNotice("The sandbox draft has been reset. Nothing was created.");
    }

    private async void CreateAndLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is null || _isBusy || _manager is null || _loadedCard.NeedsCleanup)
        {
            return;
        }

        SaveControlsToDraft();
        if (!ValidateLaunchDraft(_loadedCard.Draft))
        {
            return;
        }

        if (_loadedCard.Sandbox is null &&
            _loadedCard.Draft.FileSystemPolicyBackend ==
            AppContainerFileSystemPolicyBackend.BrokeredFileSystem &&
            !ConfirmBrokeredFileSystemExperiment())
        {
            return;
        }

        var card = _loadedCard;
        var manager = _manager;
        var existingSandbox = card.Sandbox;
        var sandboxOptions = BuildSandboxOptions(card.Draft);
        var launchOptions = BuildLaunchOptions(card.Draft);
        SetBusy(true);
        try
        {
            AppContainerLaunchResult launch;
            if (existingSandbox is null)
            {
                var creation = await Task.Run(
                    () => manager.CreateAndLaunch(
                        sandboxOptions,
                        launchOptions)).ConfigureAwait(true);
                launch = creation.FirstLaunch;
                AttachCreatedSandbox(card, creation.Sandbox);
            }
            else
            {
                launch = await Task.Run(
                    () => existingSandbox.Launch(launchOptions)).ConfigureAwait(true);
                card.Refresh();
            }

            if (_cards.Contains(card))
            {
                SandboxList.SelectedItem = card;
                LoadSelectedCard();
                ShowNotice(
                    $"Launched PID {launch.ProcessId} in sandbox {card.Sandbox!.Sid}." +
                    (launch.Warnings.Count > 0 ? " " + string.Join(" ", launch.Warnings) : string.Empty));
                ReportMissedResourcePolicyCleanup(card);
            }
        }
        catch (Exception exception)
        {
            AddPendingCleanupCards(card);
            var cleanupPending = manager.Sandboxes.Any(
                sandbox => sandbox.IsClosed && !sandbox.CleanupCompleted);
            var brokeredFileSystemFailure =
                exception is AppContainerException
                {
                    Operation:
                        AppContainerOperation.ConfigureBrokeredFileSystem
                };
            ShowNotice(
                cleanupPending
                    ? "Launch failed and cleanup could not finish. The affected sandbox is retained; select Retry cleanup."
                    : brokeredFileSystemFailure && card.IsActive
                    ? "Launch stopped before process creation. The BFS update may " +
                      "be uncertain; close the sandbox to force policy cleanup."
                    : brokeredFileSystemFailure
                    ? "Launch failed before process creation. Shackles attempted " +
                      "to clear BFS policy; review the error for cleanup details."
                    : card.IsActive
                    ? "Launch failed. The existing sandbox remains available."
                    : "Launch failed. The new profile and tracked grants were cleaned up; the draft remains editable.");
            MessageBox.Show(
                Window.GetWindow(this),
                exception.Message,
                existingSandbox is not null
                    ? "Could not launch in sandbox"
                    : "Could not create sandbox",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
            if (_cards.Contains(card))
            {
                card.Refresh();
                RefreshPreview();
            }
        }
    }

    private bool ConfirmBrokeredFileSystemExperiment()
    {
        var support = _manager!.BrokeredFileSystemSupport;
        var warnings = support.Warnings.Count == 0
            ? string.Empty
            : Environment.NewLine + Environment.NewLine +
              string.Join(Environment.NewLine + Environment.NewLine, support.Warnings);
        return MessageBox.Show(
                   Window.GetWindow(this),
                   "Continue with the Brokered File System experiment? " +
                   "Shackles will run the OS-shipped bfscfg.exe with a 10-second " +
                   "process timeout. A kernel-side stall may outlive that timeout." +
                   warnings,
                   "Use experimental Brokered File System policy",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning,
                   MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async void CloseSandbox_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedCard is { } card)
        {
            await CloseSandboxAsync(card).ConfigureAwait(true);
        }
    }

    internal async Task CloseSandboxAsync(AppContainerSandboxCard card)
    {
        if (_disposed || _isBusy || !_cards.Contains(card))
        {
            return;
        }

        if (card.Sandbox is null)
        {
            RemoveCard(card);
            return;
        }

        var snapshot = card.Sandbox.GetSnapshot();
        var trackedCount = snapshot.ProcessIds.Count;
        var descendantNotice = card.Draft.AllowChildren
            ? " Descendants are not tracked and may continue running."
            : string.Empty;
        var question = trackedCount == 0
            ? $"Close '{card.DisplayName}' and remove its tracked grants and Windows profile?" +
              descendantNotice
            : $"Close '{card.DisplayName}'? This terminates {trackedCount} directly launched " +
              $"process{(trackedCount == 1 ? string.Empty : "es")}, removes tracked grants, " +
              "and deletes the Windows profile." + descendantNotice;
        if (!_confirmSandboxClose(question,
                trackedCount == 0 ? MessageBoxImage.Question : MessageBoxImage.Warning))
        {
            return;
        }

        SetBusy(true);
        try
        {
            var cleanup = await Task.Run(card.Sandbox.Close).ConfigureAwait(true);
            if (cleanup.Completed)
            {
                RemoveCard(card);
            }
            else
            {
                card.Refresh();
                if (ReferenceEquals(_loadedCard, card))
                {
                    LoadSelectedCard();
                }
            }
            if (!cleanup.Completed)
            {
                _reportCleanupWarnings(cleanup.Warnings);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            card.Refresh();
            if (ReferenceEquals(_loadedCard, card))
            {
                LoadSelectedCard();
            }

            ShowNotice($"Sandbox cleanup could not finish. Retry cleanup: {exception.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    internal static AppContainerSandboxOptions BuildSandboxOptions(
        AppContainerSandboxDraft draft)
    {
        var capabilities = new List<string>();
        if (draft.InternetClient)
        {
            capabilities.Add("internetClient");
        }

        if (draft.InternetServer)
        {
            capabilities.Add("internetClientServer");
        }

        if (draft.PrivateNetwork)
        {
            capabilities.Add("privateNetworkClientServer");
        }

        if (draft.NetworkCredentials)
        {
            capabilities.Add("enterpriseAuthentication");
            capabilities.Add("developmentModeNetwork");
        }

        if (draft.PicturesLibrary)
        {
            capabilities.Add("picturesLibrary");
        }

        if (draft.VideosLibrary)
        {
            capabilities.Add("videosLibrary");
        }

        if (draft.MusicLibrary)
        {
            capabilities.Add("musicLibrary");
        }

        if (draft.RemovableStorage)
        {
            capabilities.Add("removableStorage");
        }

        capabilities.AddRange(draft.CustomCapabilityNames);
        return new AppContainerSandboxOptions
        {
            DisplayName = draft.Name.Trim(),
            IsolationMode = draft.UseLowPrivilege
                ? AppContainerIsolationMode.LowPrivilege
                : AppContainerIsolationMode.Standard,
            FileSystemPolicyBackend = draft.FileSystemPolicyBackend,
            RestrictChildProcessCreation = !draft.AllowChildren,
            UseMinimalEnvironment = draft.UseMinimalEnvironment,
            CapabilityNames = capabilities
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            FileSystemGrants = draft.FileGrants
                .Select(grant => new FileSystemGrant(
                    grant.Path,
                    grant.IsDirectory,
                    grant.AccessIndex == 0
                        ? FileSystemGrantAccess.ReadExecute
                        : FileSystemGrantAccess.ReadWriteDelete))
                .ToArray(),
            RegistryGrants = draft.RegistryGrants
                .Select(grant => BuildRegistryGrant(grant.Path, grant.AccessIndex, grant.ViewIndex))
                .ToArray()
        };
    }

    private static RegistryGrant BuildRegistryGrant(string path, int accessIndex, int viewIndex) =>
        new(
            path,
            accessIndex == 0
                ? RegistryGrantAccess.Read
                : RegistryGrantAccess.ReadWrite,
            viewIndex switch
            {
                1 => RegistryGrantView.Registry32,
                2 => RegistryGrantView.Registry64,
                _ => RegistryGrantView.Automatic
            });

    internal static AppContainerLaunchOptions BuildLaunchOptions(
        AppContainerSandboxDraft draft)
    {
        var workingDirectory = PathInput.Clean(draft.WorkingDirectory);
        return new AppContainerLaunchOptions(PathInput.Clean(draft.ExecutablePath))
        {
            Arguments = draft.Arguments,
            WorkingDirectory = workingDirectory.Length == 0 ? null : workingDirectory,
            IncludeTargetDirectoryGrant = draft.IncludeTargetAccess
        };
    }

    internal static string? FindInvalidCapabilityName(IEnumerable<string> capabilityNames) =>
        capabilityNames.FirstOrDefault(name =>
            name.Length > MaximumCapabilityNameLength ||
            !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'));

    private bool ValidateLaunchDraft(AppContainerSandboxDraft draft)
    {
        if (_loadedCard?.IsActive != true &&
            string.IsNullOrWhiteSpace(draft.Name))
        {
            ShowNotice("Give the sandbox a name before creating it.");
            SandboxNameTextBox.Focus();
            return false;
        }

        if (_loadedCard?.IsActive != true &&
            draft.FileSystemPolicyBackend ==
            AppContainerFileSystemPolicyBackend.BrokeredFileSystem &&
            _manager?.BrokeredFileSystemSupport.IsAvailable != true)
        {
            ShowNotice(_manager?.BrokeredFileSystemSupport.Summary ?? "AppContainer support is still loading.");
            BrokeredFileSystemRadio.Focus();
            return false;
        }

        if (_loadedCard?.IsActive != true &&
            FindInvalidCapabilityName(draft.CustomCapabilityNames) is { } invalidCapability)
        {
            ShowNotice(
                $"'{invalidCapability}' is not a valid capability name. Use one name per line " +
                $"with only letters, digits, '.', '_' or '-' (up to {MaximumCapabilityNameLength} characters).");
            SharedAccessTabs.SelectedItem = CapabilitiesTab;
            CustomCapabilitiesTextBox.Focus();
            return false;
        }

        return SandboxLaunchValidation.ValidatePaths(
            draft.ExecutablePath, draft.WorkingDirectory,
            ExecutablePathTextBox, WorkingDirectoryTextBox, ShowNotice);
    }

    private void SandboxChanged(
        object? sender,
        AppContainerSandboxChangedEventArgs eventArgs)
    {
        if (_disposed || sender is not AppContainerSandbox sandbox)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            var card = _cards.FirstOrDefault(item =>
                ReferenceEquals(item.Sandbox, sandbox));
            if (card is null)
            {
                return;
            }

            if (eventArgs.Closed)
            {
                card.Refresh();
                if (sandbox.CleanupCompleted) { RemoveCard(card); }
                else if (ReferenceEquals(_loadedCard, card)) { LoadSelectedCard(); }

                return;
            }

            card.Refresh();
            if (ReferenceEquals(_loadedCard, card))
            {
                RefreshPreview();
            }

            if (eventArgs.ResourcePolicyCleanupAttempted)
            {
                ReportResourcePolicyCleanup(card, eventArgs);
            }
        });
    }

    internal void AttachCreatedSandbox(AppContainerSandboxCard card, AppContainerSandbox sandbox)
    {
        card.Attach(sandbox);
        sandbox.Changed += SandboxChanged;
    }

    // The first process can exit, and release its policy, before the view
    // subscribes to the new sandbox.
    internal void ReportMissedResourcePolicyCleanup(AppContainerSandboxCard card)
    {
        if (card.Sandbox?.LastResourcePolicyCleanup is { } cleanup)
        {
            ReportResourcePolicyCleanup(card, cleanup);
        }
    }

    private void ReportResourcePolicyCleanup(
        AppContainerSandboxCard card,
        AppContainerSandboxChangedEventArgs cleanup)
    {
        if (ReferenceEquals(card.ReportedResourcePolicyCleanup, cleanup))
        {
            return;
        }

        card.ReportedResourcePolicyCleanup = cleanup;
        if (cleanup.CleanupWarnings.Count == 0)
        {
            ShowNotice(
                "The sandbox is idle. Its temporary ACL and BFS policy " +
                "changes were removed; the profile remains available " +
                "for another launch.");
        }
        else
        {
            _reportIdleCleanupWarnings(cleanup.CleanupWarnings);
        }
    }

    private void RemoveCard(AppContainerSandboxCard card)
    {
        if (!_cards.Contains(card))
        {
            return;
        }

        if (card.Sandbox is not null)
        {
            card.Sandbox.Changed -= SandboxChanged;
        }

        var oldIndex = _cards.IndexOf(card);
        var wasSelected = ReferenceEquals(SandboxList.SelectedItem, card);
        _cards.Remove(card);
        if (wasSelected && _cards.Count > 0)
        {
            SandboxList.SelectedIndex = Math.Clamp(oldIndex, 0, _cards.Count - 1);
        }
        else if (_cards.Count == 0)
        {
            SandboxList.SelectedItem = null;
            _loadedCard = null;
        }

        UpdateEmptyStates();
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        OperationProgress.Visibility = busy
            ? Visibility.Visible
            : Visibility.Collapsed;
        CloseSandboxButton.IsEnabled = !busy && _loadedCard is not null;
        SandboxList.IsEnabled = !busy;
        SandboxList.IsNewEnabled = !busy && _manager is not null;
        EmptyNewSandboxButton.IsEnabled = !busy && _manager is not null;
        SandboxEditorScrollViewer.IsEnabled = !busy && _loadedCard?.NeedsCleanup != true;
        CreateAndLaunchButton.IsEnabled = !busy && _manager is not null &&
                                         _loadedCard is { NeedsCleanup: false };
        PolicyControlsPanel.IsEnabled = !busy && _loadedCard?.IsActive != true;
        SharedAccessTabs.IsEnabled = !busy && _loadedCard?.IsActive != true;
        ResetDraftButton.IsEnabled =
            !busy && _loadedCard is { IsActive: false };
    }

    private void UpdateEmptyStates()
    {
        var hasSelection = SandboxList.SelectedItem is AppContainerSandboxCard;
        EmptyEditorState.Visibility = hasSelection
            ? Visibility.Collapsed
            : Visibility.Visible;
        SandboxEditorHost.Visibility = hasSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateNoticeVisibility();
        SetBusy(_isBusy);
    }

    private void ShowNotice(string message)
    {
        WorkspaceNoticeText.Text = message;
        EmptyWorkspaceNoticeText.Text = message.Replace('\r', ' ').Replace('\n', ' ');
        EmptyWorkspaceNoticeText.ToolTip = message;
        UpdateNoticeVisibility();
    }

    private void UpdateNoticeVisibility()
    {
        var hasSelection = SandboxList.SelectedItem is AppContainerSandboxCard;
        var hasNotice = !string.IsNullOrWhiteSpace(WorkspaceNoticeText.Text);
        EmptyWorkspaceNotice.Visibility = !hasSelection && hasNotice
            ? Visibility.Visible
            : Visibility.Collapsed;
        WorkspaceNotice.Visibility = hasSelection && hasNotice
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    internal void AddPendingCleanupCards(AppContainerSandboxCard draftCard)
    {
        foreach (var sandbox in _manager?.Sandboxes ?? [])
        {
            if (!sandbox.IsClosed || sandbox.CleanupCompleted || _cards.Any(card => ReferenceEquals(card.Sandbox, sandbox))) { continue; }
            var card = draftCard.Sandbox is null &&
                       string.Equals(draftCard.Draft.Name.Trim(), sandbox.DisplayName, StringComparison.Ordinal)
                ? draftCard
                : new AppContainerSandboxCard(sandbox.DisplayName);
            card.Attach(sandbox);
            sandbox.Changed += SandboxChanged;
            if (!_cards.Contains(card)) { _cards.Add(card); }
            SandboxList.SelectedItem = card;
            LoadSelectedCard();
        }
    }

    public async Task<IReadOnlyList<string>> CloseAllAsync()
    {
        if (_initializationTask is { } initialization) { await initialization.ConfigureAwait(true); }
        if (_manager is not { } manager) { return []; }
        SetBusy(true);
        try
        {
            var results = await Task.Run(manager.CloseAll).ConfigureAwait(true);
            foreach (var card in _cards.ToArray())
            {
                if (card.Sandbox?.CleanupCompleted == true) { RemoveCard(card); }
                else { card.Refresh(); }
            }
            if (_loadedCard is not null) { LoadSelectedCard(); }
            return results.Where(result => !result.Completed)
                .SelectMany(result => result.Warnings.Select(warning => $"Sandbox '{result.DisplayName}': {warning}"))
                .ToArray();
        }
        finally { if (!_disposed) { SetBusy(false); } }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var card in _cards)
        {
            if (card.Sandbox is not null)
            {
                card.Sandbox.Changed -= SandboxChanged;
            }
        }

        _manager?.Dispose();
    }
}

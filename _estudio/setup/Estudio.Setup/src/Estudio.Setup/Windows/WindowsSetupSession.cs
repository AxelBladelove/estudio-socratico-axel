using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using Estudio.Setup.Core;
using Estudio.Setup.Services;

namespace Estudio.Setup.Windows;

public sealed class WindowsSetupSession : INotifyPropertyChanged, IDesiredStateSetupProgressSink
{
    private const string GitHubWebLoginArguments = "auth login --web --clipboard --hostname github.com --git-protocol https";
    private const string GitHubWebLoginDisplayCommand = "gh auth login --web --clipboard --hostname github.com --git-protocol https";
    private const string GitHubSwitchArguments = "auth switch --hostname github.com";
    private const string GitHubSwitchDisplayCommand = "gh auth switch --hostname github.com";
    private const string GitHubLogoutUserDisplayCommandPrefix = "gh auth logout --hostname github.com --user";

    private readonly SetupApplicationHost _host;
    private readonly Func<string> _currentDirectoryProvider;
    private readonly Func<ICommandRunner> _commandRunnerFactory;
    private readonly IUriLauncher _uriLauncher;
    private readonly IVsCodeWorkspaceLauncher _vsCodeWorkspaceLauncher;
    private readonly Func<string?> _userProfileProvider;
    private readonly SetupOptions _baselineOptions;
    private readonly Func<SetupOptions, string, string, ICommandRunner, IDesiredStateSetupProgressSink, CancellationToken, Task<DesiredStateSetupRunArtifacts>> _runDesiredStateAsync;

    private SetupLaunchContext? _context;
    private SetupExecutionArtifacts? _lastArtifacts;
    private WindowsInstallerScreen _currentScreen;
    private SetupMode _selectedMode;
    private SetupMode _activeRunMode;
    private string _installationFolder;
    private string _selectedFolderMessage;
    private string _githubStatus;
    private string _exercismStatus;
    private string _exercismToken;
    private string _statusHeadline;
    private string _statusBody;
    private string? _gitHubUserName;
    private string _gitHubActionErrorHeadline;
    private string _gitHubActionErrorBody;
    private string _gitHubActionErrorTechnicalDetails;
    private bool _isRunning;
    private bool _showTechnicalDetails;
    private bool _isRefreshingAccounts;
    private bool _isGitHubBusy;
    private bool _isGitHubConnected;
    private bool _gitHubAccountConfirmed;
    private bool _isExercismReady;
    private bool _needsExercismTrackActivation;
    private GitHubRetryAction _lastGitHubRetryAction;

    public WindowsSetupSession(
        SetupApplicationHost? host = null,
        SetupOptions? baselineOptions = null,
        Func<string>? currentDirectoryProvider = null,
        Func<string>? appBaseDirectoryProvider = null,
        Func<ICommandRunner>? commandRunnerFactory = null,
        IUriLauncher? uriLauncher = null,
        IVsCodeWorkspaceLauncher? vsCodeWorkspaceLauncher = null,
        Func<string?>? userProfileProvider = null,
        Func<SetupOptions, string, string, ICommandRunner, IDesiredStateSetupProgressSink, CancellationToken, Task<DesiredStateSetupRunArtifacts>>? runDesiredStateAsync = null)
    {
        _host = host ?? new SetupApplicationHost(appBaseDirectoryProvider?.Invoke(), commandRunnerFactory);
        _baselineOptions = baselineOptions ?? new SetupOptions(SetupMode.Verify, Engine: SetupExecutionEngine.DesiredState);
        _currentDirectoryProvider = currentDirectoryProvider ?? (() => Directory.GetCurrentDirectory());
        _commandRunnerFactory = commandRunnerFactory ?? (() => new ProcessCommandRunner());
        _uriLauncher = uriLauncher ?? new ShellUriLauncher();
        _vsCodeWorkspaceLauncher = vsCodeWorkspaceLauncher ?? new VsCodeWorkspaceLauncher();
        _userProfileProvider = userProfileProvider ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _runDesiredStateAsync = runDesiredStateAsync ?? ((options, workspaceRoot, studentAlias, commandRunner, progress, cancellationToken) => new DesiredStateSetupCoordinator().RunAndPersistAsync(options, workspaceRoot, studentAlias, commandRunner, progress, cancellationToken));
        _currentScreen = WindowsInstallerScreen.Welcome;
        _selectedMode = NormalizeInitialMode(_baselineOptions.Mode);
        _activeRunMode = _selectedMode;
        _installationFolder = _baselineOptions.WorkspaceRoot ?? ResolveUiDefaultWorkspaceRoot(_userProfileProvider);
        _selectedFolderMessage = string.Empty;
        _githubStatus = "Cuando termines, vuelve aqui. Yo seguire automaticamente.";
        _exercismStatus = "Abre la pagina del token, pegalo aqui y yo seguire automaticamente.";
        _exercismToken = string.Empty;
        _statusHeadline = "Vamos a preparar Estudio Socrático en tu computadora.";
        _statusBody = "El instalador creará tu espacio de trabajo, conectará tus cuentas y dejará VS Code listo para estudiar sin pasos técnicos.";
        _gitHubUserName = null;
        _gitHubActionErrorHeadline = string.Empty;
        _gitHubActionErrorBody = string.Empty;
        _gitHubActionErrorTechnicalDetails = string.Empty;
        _isGitHubConnected = false;
        _isGitHubBusy = false;
        _gitHubAccountConfirmed = false;
        _isExercismReady = false;
        _needsExercismTrackActivation = false;
        _lastGitHubRetryAction = GitHubRetryAction.None;
        QuickChecks = new ObservableCollection<InstallerQuickCheck>();
        NavigationSteps = new ObservableCollection<InstallerNavigationStep>();
        ModeOptions = new ObservableCollection<InstallerModeOption>(CreateModeOptions());
        ProgressBlocks = new ObservableCollection<InstallerProgressBlock>(WindowsSetupExperienceMapper.CreateBlocks(_selectedMode));
        SelectMode(_selectedMode);
        RefreshQuickChecks();
        RefreshNavigationSteps();
    }

    public ObservableCollection<InstallerQuickCheck> QuickChecks { get; }
    public ObservableCollection<InstallerNavigationStep> NavigationSteps { get; }
    public ObservableCollection<InstallerModeOption> ModeOptions { get; }
    public ObservableCollection<InstallerProgressBlock> ProgressBlocks { get; }

    public WindowsInstallerScreen CurrentScreen
    {
        get => _currentScreen;
        private set
        {
            if (_currentScreen == value)
            {
                return;
            }

            _currentScreen = value;
            Notify(nameof(CurrentScreen));
            Notify(nameof(IsWelcomeScreen));
            Notify(nameof(IsQuickReviewScreen));
            Notify(nameof(IsAccountsScreen));
            Notify(nameof(IsPreparingScreen));
            Notify(nameof(IsFinishedScreen));
            Notify(nameof(CanGoBack));
            Notify(nameof(BackActionText));
            RefreshNavigationSteps();
        }
    }

    public string InstallationFolder
    {
        get => _installationFolder;
        set
        {
            if (string.Equals(_installationFolder, value, StringComparison.Ordinal))
            {
                return;
            }

            _installationFolder = value;
            Notify(nameof(InstallationFolder));
        }
    }

    public string SelectedFolderMessage
    {
        get => _selectedFolderMessage;
        private set
        {
            if (string.Equals(_selectedFolderMessage, value, StringComparison.Ordinal))
            {
                return;
            }

            _selectedFolderMessage = value;
            Notify(nameof(SelectedFolderMessage));
        }
    }

    public string GitHubStatus
    {
        get => _githubStatus;
        private set
        {
            if (string.Equals(_githubStatus, value, StringComparison.Ordinal))
            {
                return;
            }

            _githubStatus = value;
            Notify(nameof(GitHubStatus));
        }
    }

    public string GitHubCardTitle => IsGitHubConnected ? "GitHub conectado" : "Conectar GitHub";

    public string GitHubCardSubtitle => IsGitHubConnected
        ? string.IsNullOrWhiteSpace(_gitHubUserName)
            ? "Tu sesión de GitHub ya está lista."
            : $"Estás usando la cuenta @{_gitHubUserName}."
        : "Necesito abrir GitHub para conectar tu cuenta.";

    public string GitHubPrimaryActionText => _isGitHubBusy
        ? "Conectando..."
        : IsGitHubConnected
            ? "GitHub listo"
            : "Abrir GitHub";

    public bool IsGitHubPrimaryActionEnabled => !IsRunning && !_isGitHubBusy && !IsGitHubConnected;
    public bool IsGitHubConnected => _isGitHubConnected;
    public bool IsGitHubBusy => _isGitHubBusy;
    public bool ShowGitHubChangeAccount => IsGitHubConnected && !_isGitHubBusy;
    public bool HasGitHubActionError => !string.IsNullOrWhiteSpace(_gitHubActionErrorHeadline);
    public string GitHubActionErrorHeadline => _gitHubActionErrorHeadline;
    public string GitHubActionErrorBody => _gitHubActionErrorBody;
    public string GitHubActionErrorTechnicalDetails => _gitHubActionErrorTechnicalDetails;

    public string ExercismStatus
    {
        get => _exercismStatus;
        private set
        {
            if (string.Equals(_exercismStatus, value, StringComparison.Ordinal))
            {
                return;
            }

            _exercismStatus = value;
            Notify(nameof(ExercismStatus));
        }
    }

    public string ExercismCardTitle => IsExercismReady
        ? "Exercism listo"
        : _needsExercismTrackActivation
            ? "Activar ejercicios de C"
            : "Conectar Exercism";

    public string ExercismCardSubtitle => IsExercismReady
        ? "Tu cuenta ya puede descargar y validar ejercicios de C."
        : _needsExercismTrackActivation
            ? "Solo falta activar una vez el track de C en Exercism."
            : "Usaremos Exercism para preparar y validar tus ejercicios de C.";

    public string ExercismPrimaryActionText => _needsExercismTrackActivation || IsExercismReady
        ? "Abrir Exercism"
        : "Abrir página del token";

    public bool ShowExercismTokenInput => !IsExercismReady && !_needsExercismTrackActivation;
    public bool IsExercismReady => _isExercismReady;

    public string ExercismToken
    {
        get => _exercismToken;
        set
        {
            if (string.Equals(_exercismToken, value, StringComparison.Ordinal))
            {
                return;
            }

            _exercismToken = value;
            Notify(nameof(ExercismToken));
        }
    }

    public string StatusHeadline
    {
        get => _statusHeadline;
        private set
        {
            if (string.Equals(_statusHeadline, value, StringComparison.Ordinal))
            {
                return;
            }

            _statusHeadline = value;
            Notify(nameof(StatusHeadline));
        }
    }

    public string StatusBody
    {
        get => _statusBody;
        private set
        {
            if (string.Equals(_statusBody, value, StringComparison.Ordinal))
            {
                return;
            }

            _statusBody = value;
            Notify(nameof(StatusBody));
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning == value)
            {
                return;
            }

        _isRunning = value;
        Notify(nameof(IsRunning));
        Notify(nameof(PreparingPrimaryActionText));
        Notify(nameof(CanGoBack));
        Notify(nameof(BackActionText));
        Notify(nameof(CanStartInstallation));
    }
    }

    public bool ShowTechnicalDetails
    {
        get => _showTechnicalDetails;
        set
        {
            if (_showTechnicalDetails == value)
            {
                return;
            }

            _showTechnicalDetails = value;
            Notify(nameof(ShowTechnicalDetails));
        }
    }

    public string TechnicalDetails => string.Join(Environment.NewLine + Environment.NewLine, ProgressBlocks.Where(block => !string.IsNullOrWhiteSpace(block.TechnicalMessage)).Select(block => $"{block.Title}{Environment.NewLine}{block.TechnicalMessage}"));
    public bool HasFailures => ProgressBlocks.Any(IsIssueBlock);
    public bool CanOpenWorkspace => _lastArtifacts?.Success == true && _context is not null;
    public SetupMode SelectedMode => _selectedMode;
    public SetupMode ActiveRunMode => _activeRunMode;
    public string SelectedModeActionText => SelectedModeOption?.ActionText ?? "Continuar";
    public string PreparingPrimaryActionText => IsRunning
        ? RunningActionText(_activeRunMode)
        : HasFailures
            ? IssueActionText(_activeRunMode)
            : RunningActionText(_activeRunMode);
    public bool CanGoBack => !IsRunning && CurrentScreen switch
    {
        WindowsInstallerScreen.QuickReview => true,
        WindowsInstallerScreen.Accounts => true,
        WindowsInstallerScreen.Preparing => HasFailures,
        _ => false,
    };
    public string BackActionText => CurrentScreen == WindowsInstallerScreen.Preparing
        ? "Volver a modos"
        : "Atrás";
    public bool SelectedModeRequiresAccounts => SelectedMode is SetupMode.Install or SetupMode.Update or SetupMode.Reinstall or SetupMode.Repair;
    public bool CanStartInstallation => !IsRunning && !_isGitHubBusy && (!SelectedModeRequiresAccounts || (IsGitHubConnected && IsExercismReady));
    public string AccountsReadinessMessage => CanStartInstallation
        ? SelectedModeRequiresAccounts
            ? "Todo está listo para preparar tu computadora."
            : SelectedMode == SetupMode.Uninstall
                ? "Puedo limpiar las integraciones locales de Estudio sin tocar Git, VS Code, GitHub CLI ni Exercism global."
                : "Puedo comprobar el estado actual sin pedirte credenciales."
        : !IsGitHubConnected
            ? IsExercismReady
                ? "Conecta GitHub para continuar."
                : "Conecta GitHub y deja Exercism listo para continuar."
            : _needsExercismTrackActivation
                ? "Abre Exercism una vez para activar los ejercicios de C y vuelve aquí."
                : "Deja Exercism listo para continuar.";
    public bool IsWelcomeScreen => CurrentScreen == WindowsInstallerScreen.Welcome;
    public bool IsQuickReviewScreen => CurrentScreen == WindowsInstallerScreen.QuickReview;
    public bool IsAccountsScreen => CurrentScreen == WindowsInstallerScreen.Accounts;
    public bool IsPreparingScreen => CurrentScreen == WindowsInstallerScreen.Preparing;
    public bool IsFinishedScreen => CurrentScreen == WindowsInstallerScreen.Finished;
    private InstallerModeOption? SelectedModeOption => ModeOptions.FirstOrDefault(option => option.Mode == SelectedMode);

    public event PropertyChangedEventHandler? PropertyChanged;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        RefreshQuickChecks();
        return RefreshAccountsAsync(cancellationToken, allowExternalGuidance: false);
    }

    public void GoToReview()
    {
        CurrentScreen = WindowsInstallerScreen.QuickReview;
        StatusHeadline = "Revisemos lo básico antes de empezar.";
        StatusBody = "Estoy comprobando que tu computadora puede preparar Estudio Socrático sin pasos manuales.";
    }

    public void GoToWelcome()
    {
        CurrentScreen = WindowsInstallerScreen.Welcome;
        StatusHeadline = "Vamos a preparar Estudio Socrático en tu computadora.";
        StatusBody = "El instalador creará tu espacio de trabajo, conectará tus cuentas y dejará VS Code listo para estudiar sin pasos técnicos.";
    }

    public void GoToAccounts()
    {
        CurrentScreen = WindowsInstallerScreen.Accounts;
        StatusHeadline = "Conectemos tus cuentas.";
        StatusBody = "Usaremos GitHub para crear tu copia del proyecto y Exercism para preparar tus ejercicios de C.";
    }

    public void GoBack()
    {
        if (!CanGoBack)
        {
            return;
        }

        switch (CurrentScreen)
        {
            case WindowsInstallerScreen.QuickReview:
                GoToWelcome();
                break;
            case WindowsInstallerScreen.Accounts:
                GoToReview();
                break;
            case WindowsInstallerScreen.Preparing:
                GoToAccounts();
                break;
        }
    }

    public async Task ConnectGitHubAsync(CancellationToken cancellationToken)
    {
        ClearGitHubActionError();
        await RunGitHubWebLoginAsync(forceRelogin: false, cancellationToken);
    }

    public async Task<GitHubAccountSwitchContext> GetGitHubAccountSwitchContextAsync(CancellationToken cancellationToken)
    {
        var commandRunner = _commandRunnerFactory();
        return await GetGitHubAccountSwitchContextAsync(commandRunner, cancellationToken);
    }

    public void ConfirmGitHubAccount()
    {
        if (!IsGitHubConnected)
        {
            return;
        }

        ClearGitHubActionError();
        _gitHubAccountConfirmed = true;
        GitHubStatus = string.IsNullOrWhiteSpace(_gitHubUserName)
            ? "Usaré tu sesión actual para crear tu copia del proyecto."
            : $"Usaré @{_gitHubUserName} para crear tu copia del proyecto.";
        NotifyGitHubState();
    }

    public async Task<bool> SwitchGitHubAccountAutomaticallyAsync(CancellationToken cancellationToken)
    {
        ClearGitHubActionError();
        _lastGitHubRetryAction = GitHubRetryAction.SwitchAutomatically;
        var commandRunner = _commandRunnerFactory();
        SetGitHubBusy(true);
        NotifyGitHubState();
        try
        {
            var result = await commandRunner.RunAsync("gh", GitHubSwitchArguments, new CommandExecutionOptions(Timeout: TimeSpan.FromSeconds(30)), cancellationToken);
            if (!result.WasStarted)
            {
                SetGitHubActionError(
                    "No pude cambiar la cuenta automáticamente.",
                    "Intentaré abrir el flujo web de GitHub desde la app si reintentas.",
                    result.StandardError);
                return false;
            }

            if (!result.IsSuccess)
            {
                SetGitHubActionError(
                    "No pude cambiar la cuenta automáticamente.",
                    "Intentaré abrir el flujo web de GitHub desde la app si reintentas.",
                    FirstNonEmptyLine(result.StandardError, result.StandardOutput, GitHubSwitchDisplayCommand));
                return false;
            }

            await RefreshGitHubStatusAsync(cancellationToken);
            return true;
        }
        finally
        {
            SetGitHubBusy(false);
        }
    }

    public async Task RetryGitHubActionAsync(CancellationToken cancellationToken)
    {
        switch (_lastGitHubRetryAction)
        {
            case GitHubRetryAction.SwitchAutomatically:
                if (!await SwitchGitHubAccountAutomaticallyAsync(cancellationToken))
                {
                    await RunGitHubWebLoginAsync(forceRelogin: true, cancellationToken);
                }
                break;
            case GitHubRetryAction.LoginInApp:
                await RunGitHubWebLoginAsync(forceRelogin: false, cancellationToken);
                break;
            case GitHubRetryAction.ReLoginInApp:
                await RunGitHubWebLoginAsync(forceRelogin: true, cancellationToken);
                break;
        }
    }

    public void OpenExercismTokenPage()
    {
        var target = _needsExercismTrackActivation || IsExercismReady
            ? Steps.ExercismCTrackStep.CTrackUrl
            : Steps.ExercismCTrackStep.TokenUrl;
        _uriLauncher.Open(target);
        ExercismStatus = _needsExercismTrackActivation
            ? "Activa los ejercicios de C en Exercism y vuelve aquí. Yo seguiré automáticamente."
            : "Cuando copies el token, pégalo aquí. Yo lo validaré automáticamente.";
    }

    public void UseInstallationFolder(string folder)
    {
        InstallationFolder = folder;
        SelectedFolderMessage = $"Tu carpeta de estudio será {folder}.";
        RefreshQuickChecks();
    }

    public void SelectMode(SetupMode mode)
    {
        _selectedMode = NormalizeSelectableMode(mode);
        foreach (var option in ModeOptions)
        {
            option.IsSelected = option.Mode == _selectedMode;
        }

        Notify(nameof(SelectedMode));
        Notify(nameof(SelectedModeActionText));
        Notify(nameof(SelectedModeRequiresAccounts));
        Notify(nameof(PreparingPrimaryActionText));
        Notify(nameof(CanStartInstallation));
        Notify(nameof(AccountsReadinessMessage));
        RefreshNavigationSteps();
    }

    public async Task<bool> ChangeGitHubAccountAsync(CancellationToken cancellationToken)
    {
        ClearGitHubActionError();
        var switchContext = await GetGitHubAccountSwitchContextAsync(cancellationToken);
        if (switchContext.CanSwitchAutomatically && await SwitchGitHubAccountAutomaticallyAsync(cancellationToken))
        {
            return true;
        }

        return await RunGitHubWebLoginAsync(forceRelogin: true, cancellationToken);
    }

    public async Task StartInstallationAsync(SetupMode mode, CancellationToken cancellationToken)
    {
        SelectMode(mode);
        await RunInstallationAsync(BuildRunOptions(mode), cancellationToken);
    }

    public Task RetryFailedAsync(CancellationToken cancellationToken)
    {
        var failedBlockIds = ProgressBlocks.Where(IsIssueBlock).Select(block => block.Id).ToArray();
        if (failedBlockIds.Length == 0)
        {
            return Task.CompletedTask;
        }

        return RunInstallationAsync(BuildRunOptions(SetupMode.Repair, failedBlockIds), cancellationToken);
    }

    private async Task RunInstallationAsync(SetupOptions options, CancellationToken cancellationToken)
    {
        _activeRunMode = options.Mode;
        ResetBlocks(options.Mode);
        Notify(nameof(ActiveRunMode));
        Notify(nameof(PreparingPrimaryActionText));
        IsRunning = true;
        try
        {
            CurrentScreen = WindowsInstallerScreen.Preparing;
            StatusHeadline = RunStartedHeadline(options.Mode);
            StatusBody = RunStartedBody(options.Mode);

            Environment.SetEnvironmentVariable(Steps.ExercismCTrackStep.TokenEnvironmentVariable, string.IsNullOrWhiteSpace(ExercismToken) ? null : ExercismToken);

            _context = _host.CreateLaunchContext(options, _currentDirectoryProvider());
            var artifacts = await _runDesiredStateAsync(
                _context.Options,
                _context.WorkspaceRoot,
                _context.StudentAlias,
                _context.CommandRunner,
                this,
                cancellationToken);
            _lastArtifacts = SetupExecutionArtifacts.FromDesiredState(artifacts);

            if (_lastArtifacts.Success)
            {
                StatusHeadline = RunSuccessHeadline(options.Mode);
                StatusBody = RunSuccessBody(options.Mode);
                CurrentScreen = WindowsInstallerScreen.Finished;
            }
            else
            {
                var issue = FirstIssueBlock(includePending: true);
                if (issue is not null)
                {
                    if (issue.Status == SetupExecutionBlockStatus.Failed)
                    {
                        issue.HumanMessage = WindowsSetupExperienceMapper.HumanFailureMessage(issue);
                    }

                    StatusHeadline = issue.HumanMessage;
                    StatusBody = RunIssueBody(options.Mode, issue.Status);
                }
            }

            Notify(nameof(TechnicalDetails));
            Notify(nameof(HasFailures));
            Notify(nameof(PreparingPrimaryActionText));
            Notify(nameof(CanGoBack));
            Notify(nameof(BackActionText));
            Notify(nameof(CanOpenWorkspace));
        }
        finally
        {
            IsRunning = false;
        }
    }

    public void OpenGuidedHelp()
    {
        var failed = FirstIssueBlock(includePending: false);
        var target = failed is null ? null : WindowsSetupExperienceMapper.GuidedHelpUrl(failed);
        if (!string.IsNullOrWhiteSpace(target))
        {
            _uriLauncher.Open(target);
        }
    }

    public void OpenWorkspaceInVsCode()
    {
        if (_context is null)
        {
            return;
        }

        _vsCodeWorkspaceLauncher.OpenWorkspace(_context.WorkspaceRoot, _context.StudentAlias, string.IsNullOrWhiteSpace(ExercismToken) ? null : ExercismToken);
    }

    public GuidedSolution? GetGuidedSolution(string? blockId = null)
    {
        var selectedBlockId = blockId;
        if (string.IsNullOrWhiteSpace(selectedBlockId))
        {
            selectedBlockId = FirstIssueBlock(includePending: false)?.Id;
        }

        return string.IsNullOrWhiteSpace(selectedBlockId) ? null : GuidedSolutionCatalog.ForBlock(selectedBlockId);
    }

    public void OpenExternalHelp(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _uriLauncher.Open(url);
    }

    public async Task RefreshAccountsAsync(CancellationToken cancellationToken, bool allowExternalGuidance)
    {
        if (_isRefreshingAccounts || IsRunning || _isGitHubBusy)
        {
            return;
        }

        _isRefreshingAccounts = true;
        try
        {
            await RefreshGitHubStatusAsync(cancellationToken);
            await RefreshExercismStatusAsync(cancellationToken, allowExternalGuidance);
        }
        finally
        {
            _isRefreshingAccounts = false;
        }
    }

    public async Task UpdateExercismTokenAsync(string token, CancellationToken cancellationToken)
    {
        ExercismToken = token;
        if (string.IsNullOrWhiteSpace(token))
        {
            SetExercismState(isReady: false, needsTrackActivation: false);
            ExercismStatus = "Abre la página del token, pégalo aquí y yo seguiré automáticamente.";
            return;
        }

        ExercismStatus = "Recibí tu token. Voy a validarlo automáticamente.";
        await RefreshExercismStatusAsync(cancellationToken, allowExternalGuidance: true);
    }

    public Task ReportAsync(DesiredStateSetupProgressEvent progressEvent, CancellationToken cancellationToken)
    {
        if (progressEvent is DesiredStateRunStarted runStarted)
        {
            _activeRunMode = runStarted.Mode;
            Notify(nameof(ActiveRunMode));
            Notify(nameof(PreparingPrimaryActionText));
            RefreshNavigationSteps();
        }

        WindowsSetupExperienceMapper.ApplyProgress(ProgressBlocks, progressEvent, _activeRunMode);
        if (progressEvent is DesiredStateNodePhaseStarted started)
        {
            var block = ProgressBlocks.FirstOrDefault(block => block.Id == started.NodeId);
            if (block is null)
            {
                return Task.CompletedTask;
            }

            StatusHeadline = block.Title;
            StatusBody = PhaseStartedBody(_activeRunMode, started.Phase, started.HumanMessage);
        }

        Notify(nameof(TechnicalDetails));
        Notify(nameof(HasFailures));
        Notify(nameof(PreparingPrimaryActionText));
        Notify(nameof(CanGoBack));
        Notify(nameof(BackActionText));
        return Task.CompletedTask;
    }

    private IEnumerable<InstallerQuickCheck> BuildQuickChecks()
    {
        var userProfile = _userProfileProvider() ?? string.Empty;
        var isWindows = OperatingSystem.IsWindows();
        var hasInternet = HasInternetConnection();
        yield return new InstallerQuickCheck("Versión de Windows", isWindows, isWindows ? "Tu Windows es compatible con este instalador." : "Este instalador necesita Windows para continuar.");
        yield return new InstallerQuickCheck("Conexión a internet", hasInternet, hasInternet ? "Puedo hablar con GitHub y Exercism ahora mismo." : "Ahora mismo no logro conectar con GitHub. Revisa tu internet antes de continuar.");

        var writableFolder = EnsureWritableFolder(InstallationFolder, userProfile, out var writableMessage);
        yield return new InstallerQuickCheck("Permisos de escritura", writableFolder.IsReady, writableFolder.Message);
        yield return new InstallerQuickCheck("Carpeta de trabajo", writableFolder.IsReady, writableMessage);
    }

    private InstallerQuickCheck EnsureWritableFolder(string preferredFolder, string userProfile, out string folderMessage)
    {
        try
        {
            Directory.CreateDirectory(preferredFolder);
            var probePath = Path.Combine(preferredFolder, $".probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, "ok");
            File.Delete(probePath);
            folderMessage = $"Tu carpeta de estudio será {preferredFolder}.";
            SelectedFolderMessage = folderMessage;
            return new InstallerQuickCheck("Permisos de escritura", true, "Puedo crear tu espacio de estudio en la carpeta elegida.");
        }
        catch
        {
            var fallback = ResolveUiDefaultWorkspaceRoot(() => userProfile);
            Directory.CreateDirectory(fallback);
            InstallationFolder = fallback;
            folderMessage = $"No pude escribir en esa carpeta. Voy a usar users\\{Environment.UserName}\\Estudio Socratico.";
            SelectedFolderMessage = folderMessage;
            return new InstallerQuickCheck("Permisos de escritura", false, folderMessage);
        }
    }

    private static bool HasInternetConnection()
    {
        try
        {
            using var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(3),
            };
            using var request = new HttpRequestMessage(HttpMethod.Head, "https://github.com");
            using var response = client.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task RefreshGitHubStatusAsync(CancellationToken cancellationToken)
    {
        var commandRunner = _commandRunnerFactory();
        var step = new Steps.GitHubAuthStep(commandRunner);
        var result = await step.VerifyAsync(new SetupContext(BuildRunOptions(SetupMode.Verify)), cancellationToken);
        if (!result.Success)
        {
            SetGitHubConnectionState(isConnected: false, userName: null);
            GitHubStatus = "Cuando termines, vuelve aquí. Yo seguiré automáticamente.";
            return;
        }

        var switchContext = await GetGitHubAccountSwitchContextAsync(commandRunner, cancellationToken);
        var profile = await commandRunner.RunAsync("gh", "api user", cancellationToken);
        var login = profile.IsSuccess ? TryParseGitHubLogin(profile.StandardOutput) : switchContext.ActiveUserName;
        SetGitHubConnectionState(isConnected: true, userName: login);
        _gitHubAccountConfirmed = true;
        ClearGitHubActionError();
        GitHubStatus = string.IsNullOrWhiteSpace(_gitHubUserName)
            ? "Usaré tu sesión actual para crear tu copia del proyecto."
            : $"Usaré @{_gitHubUserName} para crear tu copia del proyecto.";
        NotifyGitHubState();
    }

    private async Task<GitHubAccountSwitchContext> GetGitHubAccountSwitchContextAsync(ICommandRunner commandRunner, CancellationToken cancellationToken)
    {
        var result = await commandRunner.RunAsync("gh", "auth status --json hosts", cancellationToken);
        if (!result.WasStarted || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return BuildFallbackGitHubSwitchContext();
        }

        return ParseGitHubAccountSwitchContext(result.StandardOutput, _gitHubUserName);
    }

    private async Task RefreshExercismStatusAsync(CancellationToken cancellationToken, bool allowExternalGuidance)
    {
        string? suggestedUrl = null;
        var commandRunner = _commandRunnerFactory();
        var step = new Steps.ExercismCTrackStep(
            commandRunner,
            tokenProvider: () => string.IsNullOrWhiteSpace(ExercismToken) ? null : ExercismToken.Trim(),
            openUrl: url => suggestedUrl = url);
        var context = new SetupContext(BuildRunOptions(string.IsNullOrWhiteSpace(ExercismToken) ? SetupMode.Verify : SetupMode.Install));
        var result = string.IsNullOrWhiteSpace(ExercismToken)
            ? await step.DetectAsync(context, cancellationToken)
            : await step.InstallAsync(context, cancellationToken);

        if (result.Success)
        {
            SetExercismState(isReady: true, needsTrackActivation: false);
            ExercismStatus = "Exercism conectado y tus ejercicios de C ya están listos.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(suggestedUrl) && suggestedUrl.Contains(Steps.ExercismCTrackStep.CTrackUrl, StringComparison.OrdinalIgnoreCase))
        {
            SetExercismState(isReady: false, needsTrackActivation: true);
            ExercismStatus = "Voy a abrir Exercism para que actives tus ejercicios de C una sola vez. Luego vuelve aquí.";
            if (allowExternalGuidance)
            {
                _uriLauncher.Open(suggestedUrl);
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(ExercismToken))
        {
            SetExercismState(isReady: false, needsTrackActivation: false);
            ExercismStatus = "Recibí tu token. Voy a preparar Exercism automáticamente y te avisaré si falta un paso externo.";
            return;
        }

        SetExercismState(isReady: false, needsTrackActivation: false);
        ExercismStatus = "Abre la página del token, pégalo aquí y yo seguiré automáticamente.";
    }

    private void RefreshQuickChecks()
    {
        QuickChecks.Clear();
        foreach (var check in BuildQuickChecks())
        {
            QuickChecks.Add(check);
        }
    }

    private void RefreshNavigationSteps()
    {
        NavigationSteps.Clear();
        foreach (var step in BuildNavigationSteps())
        {
            NavigationSteps.Add(step);
        }
    }

    private IEnumerable<InstallerNavigationStep> BuildNavigationSteps()
    {
        var currentStep = CurrentScreen switch
        {
            WindowsInstallerScreen.Welcome => 1,
            WindowsInstallerScreen.QuickReview => 2,
            WindowsInstallerScreen.Accounts => 3,
            WindowsInstallerScreen.Preparing => 4,
            WindowsInstallerScreen.Finished => 5,
            _ => 1,
        };

        yield return CreateNavigationStep(1, "Bienvenida", "Elegimos tu carpeta de trabajo.", currentStep);
        yield return CreateNavigationStep(2, "Revisión rápida", "Comprobamos lo básico antes de empezar.", currentStep);
        yield return CreateNavigationStep(3, "Cuentas", "Conectamos GitHub y Exercism.", currentStep);
        var toolsStep = ToolsNavigationCopy(CurrentScreen == WindowsInstallerScreen.Preparing ? _activeRunMode : _selectedMode);
        yield return CreateNavigationStep(4, toolsStep.Title, toolsStep.Description, currentStep);
        yield return CreateNavigationStep(5, "Final", "Abres tu espacio y empiezas a estudiar.", currentStep);
    }

    private static (string Title, string Description) ToolsNavigationCopy(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => ("Verificando herramientas", "Compruebo que todo este listo."),
            SetupMode.Update => ("Actualizando herramientas", "Traigo mejoras sin rehacer tu setup."),
            SetupMode.Reinstall => ("Reinstalando herramientas", "Reaplico componentes reparables."),
            SetupMode.Repair => ("Reparando herramientas", "Arreglo los bloques que fallaron."),
            SetupMode.Uninstall => ("Limpiando integraciones", "Quito lo local sin tocar tus herramientas globales."),
            _ => ("Preparando herramientas", "Dejo tu entorno listo en VS Code."),
        };
    }

    private static IEnumerable<InstallerModeOption> CreateModeOptions()
    {
        yield return new InstallerModeOption(SetupMode.Install, "Instalar", "Primera preparación completa.", "Preparar mi computadora");
        yield return new InstallerModeOption(SetupMode.Update, "Actualizar", "Traer mejoras sin rehacer todo.", "Actualizar Estudio");
        yield return new InstallerModeOption(SetupMode.Reinstall, "Reinstalar", "Reaplicar componentes reparables.", "Reinstalar componentes");
        yield return new InstallerModeOption(SetupMode.Repair, "Reparar", "Arreglar lo que falle.", "Reparar instalación");
        yield return new InstallerModeOption(SetupMode.Verify, "Verificar", "Comprobar el estado actual.", "Verificar instalación");
        yield return new InstallerModeOption(SetupMode.Uninstall, "Desinstalar", "Quitar integraciones locales.", "Desinstalar Estudio", isDanger: true);
    }

    private static SetupMode NormalizeInitialMode(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => SetupMode.Install,
            SetupMode.Package => SetupMode.Install,
            _ => mode,
        };
    }

    private static SetupMode NormalizeSelectableMode(SetupMode mode)
    {
        return mode == SetupMode.Package ? SetupMode.Install : mode;
    }

    private static InstallerNavigationStep CreateNavigationStep(int number, string title, string description, int currentStep)
    {
        return new InstallerNavigationStep(number, title, description, isActive: currentStep == number, isCompleted: currentStep > number);
    }

    private InstallerProgressBlock? FirstIssueBlock(bool includePending)
    {
        return ProgressBlocks.FirstOrDefault(IsIssueBlock)
            ?? (includePending
                ? ProgressBlocks.FirstOrDefault(block => block.Status == SetupExecutionBlockStatus.Pending)
                : null);
    }

    private static bool IsIssueBlock(InstallerProgressBlock block)
    {
        return block.Status is SetupExecutionBlockStatus.Failed or SetupExecutionBlockStatus.Warning;
    }

    private static string RunningActionText(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "Verificando...",
            SetupMode.Update => "Actualizando...",
            SetupMode.Reinstall => "Reinstalando...",
            SetupMode.Repair => "Reparando...",
            SetupMode.Uninstall => "Desinstalando...",
            _ => "Preparando...",
        };
    }

    private static string IssueActionText(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "Verificacion incompleta",
            SetupMode.Uninstall => "Limpieza incompleta",
            _ => "Necesita atencion",
        };
    }

    private static string RunStartedHeadline(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "Verificando tu instalacion...",
            SetupMode.Update => "Actualizando Estudio...",
            SetupMode.Reinstall => "Reinstalando componentes...",
            SetupMode.Repair => "Reparando bloques pendientes...",
            SetupMode.Uninstall => "Limpiando integraciones locales...",
            _ => "Preparando herramientas...",
        };
    }

    private static string RunStartedBody(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "Voy a comprobar cada componente sin instalar ni cambiar tu sistema.",
            SetupMode.Update => "Voy a traer mejoras y mantener tu carpeta de estudio consistente.",
            SetupMode.Reinstall => "Voy a reaplicar componentes reparables para dejar el entorno coherente.",
            SetupMode.Repair => "Voy a trabajar solo sobre los bloques que necesitan atencion.",
            SetupMode.Uninstall => "Voy a quitar integraciones locales de Estudio sin desinstalar Git, VS Code, GitHub CLI ni Exercism global.",
            _ => "Esto puede tomar algunos minutos. No necesitas abrir terminales ni scripts.",
        };
    }

    private static string RunSuccessHeadline(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "Todo quedo verificado.",
            SetupMode.Update => "Estudio quedo actualizado.",
            SetupMode.Reinstall => "Los componentes quedaron reinstalados.",
            SetupMode.Repair => "Los bloques quedaron reparados.",
            SetupMode.Uninstall => "Las integraciones locales quedaron limpias.",
            _ => "Todo esta listo.",
        };
    }

    private static string RunSuccessBody(SetupMode mode)
    {
        return mode switch
        {
            SetupMode.Verify => "No encontre problemas en los componentes principales.",
            SetupMode.Uninstall => "Puedes borrar la carpeta de estudio manualmente si tambien quieres quitar tus archivos locales.",
            _ => "Puedes empezar con F9 dentro de VS Code.",
        };
    }

    private static string RunIssueBody(SetupMode mode, SetupExecutionBlockStatus status)
    {
        if (mode == SetupMode.Verify)
        {
            return status == SetupExecutionBlockStatus.Warning
                ? "La verificacion termino, pero este bloque requiere atencion. Abre la solucion guiada o corrige el dato faltante y reintenta."
                : "La verificacion encontro un error real. Puedes reintentar este bloque o abrir una solucion guiada sin salir del instalador.";
        }

        return "Puedes reintentar este bloque o abrir una solucion guiada sin salir del instalador.";
    }

    private static string PhaseStartedBody(SetupMode mode, string phase, string fallback)
    {
        if (mode == SetupMode.Verify)
        {
            return phase switch
            {
                "detect" => "Revisando lo instalado ahora mismo...",
                "plan" => "Decidiendo si hay algo que reportar...",
                "verify" => "Probando que todo funcione...",
                _ => fallback,
            };
        }

        return fallback;
    }

    private void SetGitHubConnectionState(bool isConnected, string? userName)
    {
        var normalizedUserName = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();
        if (!isConnected)
        {
            normalizedUserName = null;
        }

        if (!string.Equals(_gitHubUserName, normalizedUserName, StringComparison.OrdinalIgnoreCase) || (!isConnected && _gitHubAccountConfirmed))
        {
            _gitHubAccountConfirmed = false;
        }

        _gitHubUserName = normalizedUserName;
        _isGitHubConnected = isConnected;
        NotifyGitHubState();
    }

    private void SetGitHubBusy(bool isBusy)
    {
        if (_isGitHubBusy == isBusy)
        {
            return;
        }

        _isGitHubBusy = isBusy;
        NotifyGitHubState();
    }

    private async Task<bool> RunGitHubWebLoginAsync(bool forceRelogin, CancellationToken cancellationToken)
    {
        ClearGitHubActionError();
        _lastGitHubRetryAction = forceRelogin ? GitHubRetryAction.ReLoginInApp : GitHubRetryAction.LoginInApp;
        SetGitHubBusy(true);
        GitHubStatus = "Abriré GitHub en tu navegador. Si GitHub pide un código, ya debería estar copiado al portapapeles.";
        try
        {
            var commandRunner = _commandRunnerFactory();
            if (forceRelogin)
            {
                var loggedOut = await LogOutCurrentGitHubUserAsync(commandRunner, cancellationToken);
                if (!loggedOut)
                {
                    return false;
                }
            }

            var loginTask = commandRunner.RunAsync(
                "gh",
                GitHubWebLoginArguments,
                new CommandExecutionOptions(
                    Timeout: TimeSpan.FromMinutes(5)),
                cancellationToken);

            // Give gh a moment to generate the device code and copy it to clipboard.
            // Then open the browser ourselves — CreateNoWindow prevents gh from doing it.
            var codeDelay = Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            if (await Task.WhenAny(loginTask, codeDelay) != loginTask)
            {
                _uriLauncher.Open("https://github.com/login/device");
                GitHubStatus = "Abrí GitHub en tu navegador. Si pide un código, ya debería estar en tu portapapeles (Ctrl+V).";
            }

            var login = await loginTask;
            if (!login.WasStarted)
            {
                SetGitHubConnectionState(isConnected: false, userName: null);
                SetGitHubActionError(
                    "No pude abrir el inicio de sesión de GitHub.",
                    "GitHub CLI no está disponible todavía. Reintenta después de preparar las herramientas o instala GitHub CLI.",
                    FirstNonEmptyLine(login.StandardError, GitHubWebLoginDisplayCommand));
                return false;
            }

            if (!login.IsSuccess)
            {
                SetGitHubConnectionState(isConnected: false, userName: null);
                SetGitHubActionError(
                    "No pude completar el inicio de sesión de GitHub.",
                    "El navegador se abrió, pero GitHub CLI no confirmó la sesión. Reintenta desde aquí cuando quieras.",
                    FirstNonEmptyLine(login.StandardError, login.StandardOutput));
                return false;
            }

            await RefreshGitHubStatusAsync(cancellationToken);
            return IsGitHubConnected;
        }
        finally
        {
            SetGitHubBusy(false);
        }
    }

    private async Task<bool> LogOutCurrentGitHubUserAsync(ICommandRunner commandRunner, CancellationToken cancellationToken)
    {
        var switchContext = await GetGitHubAccountSwitchContextAsync(commandRunner, cancellationToken);
        var userName = string.IsNullOrWhiteSpace(switchContext.ActiveUserName)
            ? _gitHubUserName
            : switchContext.ActiveUserName;
        var logoutCommand = string.IsNullOrWhiteSpace(userName)
            ? "auth logout --hostname github.com"
            : $"auth logout --hostname github.com --user {userName}";
        var logoutDisplayCommand = string.IsNullOrWhiteSpace(userName)
            ? "gh auth logout --hostname github.com"
            : $"{GitHubLogoutUserDisplayCommandPrefix} {userName}";
        var logout = await commandRunner.RunAsync("gh", logoutCommand, new CommandExecutionOptions(Timeout: TimeSpan.FromSeconds(30)), cancellationToken);
        if (logout.IsSuccess || !logout.WasStarted)
        {
            if (!logout.WasStarted)
            {
                SetGitHubActionError(
                    "No pude cambiar la cuenta de GitHub.",
                    "GitHub CLI no está disponible para cerrar la sesión actual.",
                    FirstNonEmptyLine(logout.StandardError, logoutDisplayCommand));
            }

            return logout.WasStarted;
        }

        var details = FirstNonEmptyLine(logout.StandardError, logout.StandardOutput);
        if (details.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || details.Contains("no active account", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        SetGitHubActionError(
            "No pude cerrar la sesión actual de GitHub.",
            "Para cambiar de cuenta necesito que GitHub CLI cierre la sesión activa primero.",
            details);
        return false;
    }

    private void SetGitHubActionError(string headline, string body, string? technicalDetails)
    {
        _gitHubActionErrorHeadline = headline;
        _gitHubActionErrorBody = body;
        _gitHubActionErrorTechnicalDetails = string.IsNullOrWhiteSpace(technicalDetails)
            ? "No se pudo iniciar el flujo de GitHub desde el instalador."
            : technicalDetails.Trim();
        NotifyGitHubErrorState();
    }

    private void ClearGitHubActionError()
    {
        if (string.IsNullOrWhiteSpace(_gitHubActionErrorHeadline)
            && string.IsNullOrWhiteSpace(_gitHubActionErrorBody)
            && string.IsNullOrWhiteSpace(_gitHubActionErrorTechnicalDetails))
        {
            return;
        }

        _gitHubActionErrorHeadline = string.Empty;
        _gitHubActionErrorBody = string.Empty;
        _gitHubActionErrorTechnicalDetails = string.Empty;
        NotifyGitHubErrorState();
    }

    private void NotifyGitHubErrorState()
    {
        Notify(nameof(HasGitHubActionError));
        Notify(nameof(GitHubActionErrorHeadline));
        Notify(nameof(GitHubActionErrorBody));
        Notify(nameof(GitHubActionErrorTechnicalDetails));
    }

    private void SetExercismState(bool isReady, bool needsTrackActivation)
    {
        _isExercismReady = isReady;
        _needsExercismTrackActivation = needsTrackActivation;
        NotifyExercismState();
    }

    private void NotifyGitHubState()
    {
        Notify(nameof(IsGitHubConnected));
        Notify(nameof(IsGitHubBusy));
        Notify(nameof(GitHubCardTitle));
        Notify(nameof(GitHubCardSubtitle));
        Notify(nameof(GitHubPrimaryActionText));
        Notify(nameof(IsGitHubPrimaryActionEnabled));
        Notify(nameof(ShowGitHubChangeAccount));
        Notify(nameof(CanStartInstallation));
        Notify(nameof(AccountsReadinessMessage));
    }

    private void NotifyExercismState()
    {
        Notify(nameof(IsExercismReady));
        Notify(nameof(ExercismCardTitle));
        Notify(nameof(ExercismCardSubtitle));
        Notify(nameof(ExercismPrimaryActionText));
        Notify(nameof(ShowExercismTokenInput));
        Notify(nameof(CanStartInstallation));
        Notify(nameof(AccountsReadinessMessage));
    }

    private static string? TryParseGitHubLogin(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.String)
            {
                return login.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private GitHubAccountSwitchContext BuildFallbackGitHubSwitchContext()
    {
        if (string.IsNullOrWhiteSpace(_gitHubUserName))
        {
            return new GitHubAccountSwitchContext(null, Array.Empty<string>());
        }

        return new GitHubAccountSwitchContext(_gitHubUserName, new[] { _gitHubUserName });
    }

    private static GitHubAccountSwitchContext ParseGitHubAccountSwitchContext(string payload, string? fallbackUserName)
    {
        var knownUsers = new List<string>();
        var activeUserName = string.IsNullOrWhiteSpace(fallbackUserName) ? null : fallbackUserName.Trim();

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("hosts", out var hosts)
                || !hosts.TryGetProperty("github.com", out var hostEntries)
                || hostEntries.ValueKind != JsonValueKind.Array)
            {
                return new GitHubAccountSwitchContext(activeUserName, activeUserName is null ? Array.Empty<string>() : new[] { activeUserName });
            }

            foreach (var entry in hostEntries.EnumerateArray())
            {
                if (!entry.TryGetProperty("login", out var loginElement) || loginElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var login = loginElement.GetString();
                if (string.IsNullOrWhiteSpace(login))
                {
                    continue;
                }

                if (!knownUsers.Contains(login, StringComparer.OrdinalIgnoreCase))
                {
                    knownUsers.Add(login);
                }

                if (entry.TryGetProperty("active", out var activeElement)
                    && activeElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                    && activeElement.GetBoolean())
                {
                    activeUserName = login;
                }
            }
        }
        catch (JsonException)
        {
        }

        if (knownUsers.Count == 0 && !string.IsNullOrWhiteSpace(activeUserName))
        {
            knownUsers.Add(activeUserName);
        }

        return new GitHubAccountSwitchContext(activeUserName, knownUsers);
    }

    private static string FirstNonEmptyLine(params string[] values)
    {
        foreach (var value in values)
        {
            using var reader = new StringReader(value ?? string.Empty);
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    return line.Trim();
                }
            }
        }

        return string.Empty;
    }

    private void ResetBlocks(SetupMode mode)
    {
        ProgressBlocks.Clear();
        foreach (var block in WindowsSetupExperienceMapper.CreateBlocks(mode))
        {
            ProgressBlocks.Add(block);
        }

        Notify(nameof(TechnicalDetails));
        Notify(nameof(HasFailures));
        Notify(nameof(PreparingPrimaryActionText));
        Notify(nameof(CanGoBack));
        Notify(nameof(BackActionText));
    }

    private void Notify(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static string ResolveUiDefaultWorkspaceRoot(Func<string?> userProfileProvider)
    {
        var userProfile = userProfileProvider() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            userProfile = Environment.CurrentDirectory;
        }

        return Path.Combine(userProfile, "Estudio Socratico");
    }

    private SetupOptions BuildRunOptions(SetupMode mode, IReadOnlyList<string>? onlyNodeIds = null, bool forceGitHubRelogin = false)
    {
        return _baselineOptions with
        {
            Mode = mode,
            WorkspaceRoot = InstallationFolder,
            OnlyStepIds = onlyNodeIds,
            ForceGitHubRelogin = forceGitHubRelogin,
            TuiRequested = false,
            JsonProgressRequested = false,
            Engine = SetupExecutionEngine.DesiredState,
        };
    }

    private enum GitHubRetryAction
    {
        None,
        LoginInApp,
        SwitchAutomatically,
        ReLoginInApp,
    }
}

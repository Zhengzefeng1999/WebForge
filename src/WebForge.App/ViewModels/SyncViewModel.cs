namespace WebForge.App.ViewModels;

/// <summary>
/// GitHub 同步设置 ViewModel。
/// </summary>
public class SyncViewModel : ViewModelBaseWithCommands
{
    private string _remoteUrl = "";
    public string RemoteUrl
    {
        get => _remoteUrl;
        set => SetProperty(ref _remoteUrl, value);
    }

    private string _token = "";
    public string Token
    {
        get => _token;
        set => SetProperty(ref _token, value);
    }

    private string _branch = "main";
    public string Branch
    {
        get => _branch;
        set => SetProperty(ref _branch, value);
    }

    private bool _autoCommit = true;
    public bool AutoCommit
    {
        get => _autoCommit;
        set => SetProperty(ref _autoCommit, value);
    }

    private int _autoCommitDelay = 5;
    public int AutoCommitDelay
    {
        get => _autoCommitDelay;
        set => SetProperty(ref _autoCommitDelay, value);
    }

    private bool _autoPull = true;
    public bool AutoPull
    {
        get => _autoPull;
        set => SetProperty(ref _autoPull, value);
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }
}

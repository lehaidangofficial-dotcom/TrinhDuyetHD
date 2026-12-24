using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace HDBrowser;

/// <summary>
/// Tự động theo dõi thư mục dự án và đẩy thay đổi lên GitHub (git add / commit / push).
/// </summary>
public static class GitHubSync
{
    static FileSystemWatcher? _watcher;
    static CancellationTokenSource? _debounceCts;
    static readonly SemaphoreSlim SyncLock = new(1, 1);

    const string NoGit = "Máy này chưa có Git nên chưa đẩy file lên GitHub được.\n\n" +
        "Vào trang git-scm.com tải bản cho Windows về cài (miễn phí), rồi đóng Trình duyệt HD và mở lại là dùng được.";

    const string NoGh = "Máy này chưa có GitHub CLI (gh) nên chưa tự tạo repo mới được.\n\n" +
        "Vào trang cli.github.com tải về cài (miễn phí), mở cửa sổ lệnh gõ 'gh auth login' một lần để đăng nhập, rồi đóng Trình duyệt HD và mở lại.";

    /// <summary>Câu báo cho người dùng khi máy chưa có Git; null: Git chạy được.</summary>
    public static string? GitProblem() => StartProblem("git", NoGit);

    /// <summary>Windows ném lỗi (không trả null) khi máy không có chương trình, nên phải bắt ở đây.</summary>
    static string? StartProblem(string exe, string missing)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "--version") { UseShellExecute = false, CreateNoWindow = true });
            return p == null ? missing : null;
        }
        catch (Win32Exception ex)
        {
            return StartError(ex, exe, missing);
        }
    }

    /// <summary>Mã 2, 3: không tìm thấy chương trình. Mã khác (bị chặn, file hỏng...): báo lý do của Windows.</summary>
    static string StartError(Win32Exception ex, string exe, string missing) =>
        ex.NativeErrorCode is 2 or 3 ? missing : $"Không chạy được {exe}: {ex.Message}";

    public static void StartWatching(string? folder, bool enabled, Action<string> onStatus)
    {
        StopWatching();
        if (!enabled || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return;

        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
            EnableRaisingEvents = true
        };

        void OnChanged(object _, FileSystemEventArgs e)
        {
            if (e.FullPath.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase) ||
                e.FullPath.EndsWith("\\.git", StringComparison.OrdinalIgnoreCase))
                return;

            _debounceCts?.Cancel();
            var cts = _debounceCts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(3000, cts.Token);
                    var msg = await SyncFolderAsync(folder);
                    onStatus(msg);
                }
                catch (OperationCanceledException) { }
            });
        }

        _watcher.Changed += OnChanged;
        _watcher.Created += OnChanged;
        _watcher.Deleted += OnChanged;
        _watcher.Renamed += (s, e) => OnChanged(s, e);
    }

    public static void StopWatching()
    {
        _debounceCts?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
    }

    public static async Task<string> SyncFolderAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return "Chưa chọn thư mục GitHub hợp lệ.";

        if (!Directory.Exists(Path.Combine(folder, ".git")))
            return "Thư mục này chưa khởi tạo Git (.git).";

        if (GitProblem() is { } problem)
            return problem.Split('\n')[0]; // hiện trên thanh trạng thái: chỉ một dòng

        await SyncLock.WaitAsync();
        try
        {
            var status = await RunGitAsync(folder, "status", "--porcelain");
            if (status.Code != 0)
                return $"Lỗi git status: {status.Err}";
            if (string.IsNullOrWhiteSpace(status.Out))
                return "GitHub: Không có thay đổi mới.";

            var add = await RunGitAsync(folder, "add", "-A");
            if (add.Code != 0)
                return $"Lỗi git add: {add.Err}";

            var msg = $"Auto sync {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            var commit = await RunGitAsync(folder, "commit", "-m", msg);
            if (commit.Code != 0 && !commit.Out.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
                return $"Lỗi git commit: {commit.Err}";

            var push = await RunGitAsync(folder, "push");
            return push.Code == 0
                ? $"Đã đẩy lên GitHub lúc {DateTime.Now:HH:mm:ss}"
                : $"Lỗi git push: {push.Err}";
        }
        finally
        {
            SyncLock.Release();
        }
    }

    public static async Task<string> InitAndCreateRepoAsync(string folder, string repoName, bool isPrivate)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return "Thư mục không tồn tại.";
        if (string.IsNullOrWhiteSpace(repoName))
            return "Tên repo không hợp lệ.";

        // Thiếu công cụ thì báo ngay, chưa đụng gì vào thư mục của người dùng.
        if ((GitProblem() ?? StartProblem("gh", NoGh)) is { } problem)
            return problem;

        var init = await RunGitAsync(folder, "init");
        if (init.Code != 0)
            return $"Lỗi git init: {init.Err}";

        await RunGitAsync(folder, "add", "-A");
        await RunGitAsync(folder, "commit", "-m", "Initial commit");
        await RunGitAsync(folder, "branch", "-M", "main");

        var visibility = isPrivate ? "--private" : "--public";
        var gh = await RunAsync("gh", NoGh, folder, "repo", "create", repoName, visibility, "--source=.", "--remote=origin", "--push");
        return gh.Code == 0
            ? $"Đã tạo repo '{repoName}' và đẩy lên GitHub!"
            : $"Lỗi gh repo create: {gh.Err} {gh.Out}".Trim();
    }

    static Task<(int Code, string Out, string Err)> RunGitAsync(string folder, params string[] args) =>
        RunAsync("git", NoGit, folder, args);

    static async Task<(int Code, string Out, string Err)> RunAsync(string exe, string missing, string folder, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        Process? started;
        try
        {
            started = Process.Start(psi);
        }
        catch (Win32Exception ex)
        {
            return (-1, "", StartError(ex, exe, missing));
        }
        using var p = started;
        if (p == null)
            return (-1, "", missing);
        var stdout = await p.StandardOutput.ReadToEndAsync();
        var stderr = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, stdout.Trim(), stderr.Trim());
    }
}

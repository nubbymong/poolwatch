using System.Collections.Frozen;

namespace PoolWatch.Core.Storage.Preparation;

// Approved updates may narrow designated tool cache trees. Other read targets use the exact compiled templates.
internal static partial class PreparationSectionRules
{
    private static readonly FrozenDictionary<string, HarnessRule> HarnessPolicy =
        new Dictionary<string, HarnessRule>(StringComparer.Ordinal)
    {
        ["claude-code"] = new(["v06"],
            [@"%USERPROFILE%\.claude", @"%USERPROFILE%\.claude.json"],
            [@"~\.claude\projects", @"~\.claude\file-history", @"~\.claude\debug"],
            [@"%LOCALAPPDATA%\claude-cli-nodejs"], [@"<repo>\.claude\worktrees"], []),
        ["codex"] = new(["v04"],
            [@"%USERPROFILE%\.codex"],
            [@"~\.codex\sessions", @"~\.codex\archived_sessions", @"~\.codex\log"],
            [], [@"~\.codex\worktrees"], []),
        ["cursor"] = new(["v20"],
            [@"%APPDATA%\Cursor", @"%USERPROFILE%\.cursor"],
            [@"%APPDATA%\Cursor\User\workspaceStorage", @"%APPDATA%\Cursor\User\globalStorage"],
            [@"%LOCALAPPDATA%\Cursor\Cache", @"%APPDATA%\Cursor\CachedData"], [@"~\.cursor\worktrees"], []),
        ["vscode"] = new([],
            [@"%APPDATA%\Code"],
            [@"%APPDATA%\Code\User\workspaceStorage"],
            [@"%APPDATA%\Code\Cache", @"%APPDATA%\Code\CachedData", @"~\.vscode\extensions"], [], []),
        ["windsurf"] = new([],
            [@"%APPDATA%\Windsurf"],
            [@"%APPDATA%\Windsurf\User\workspaceStorage"],
            [], [], []),
        ["gemini-cli"] = new(["v19"],
            [@"%USERPROFILE%\.gemini"],
            [@"~\.gemini"],
            [], [], []),
        ["opencode"] = new(["v09"],
            [@"%LOCALAPPDATA%\opencode", @"~\.local\share\opencode"],
            [@"%LOCALAPPDATA%\opencode"],
            [], [], []),
        ["aider"] = new([],
            [@"%USERPROFILE%\.aider"],
            [@"~\.aider"],
            [], [], []),
        ["copilot"] = new(["v07", "v13"],
            [@"%APPDATA%\Code\User\globalStorage\github.copilot"],
            [@"%APPDATA%\Code\User\globalStorage\github.copilot"],
            [], [], []),
        ["ollama"] = new([],
            [@"%USERPROFILE%\.ollama"],
            [@"~\.ollama\models"],
            [@"%LOCALAPPDATA%\Ollama"], [], []),
        ["lmstudio"] = new([],
            [@"%USERPROFILE%\.lmstudio"],
            [@"~\.lmstudio\models"],
            [@"~\.cache\lm-studio"], [], []),
        ["docker"] = new([],
            [@"%LOCALAPPDATA%\Docker"],
            [],
            [], [], [@"%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx", @"%LOCALAPPDATA%\Docker\wsl\data\ext4.vhdx"]),
        ["wsl"] = new([],
            [@"%LOCALAPPDATA%\wsl"],
            [],
            [], [], [@"%LOCALAPPDATA%\Packages\*\LocalState\ext4.vhdx"]),
        ["jetbrains"] = new([],
            [@"%LOCALAPPDATA%\JetBrains", @"%APPDATA%\JetBrains"],
            [@"%LOCALAPPDATA%\JetBrains\*\caches"],
            [], [], []),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Codex defaults to ~/.codex and creates its temporary helpers under CODEX_HOME/tmp.
    // https://github.com/openai/codex/blob/main/codex-rs/core/src/config/mod.rs
    // https://github.com/openai/codex/blob/main/codex-rs/arg0/src/lib.rs
    private static readonly FrozenDictionary<string, TempRule> TempPolicy =
        new Dictionary<string, TempRule>(StringComparer.Ordinal)
    {
        ["user-temp"] = new("%TEMP%", true, false, null),
        ["windows-temp"] = new(@"%SystemRoot%\Temp", true, false, null),
        ["inet-cache"] = new(@"%LOCALAPPDATA%\Microsoft\Windows\INetCache", true, false, null),
        ["wer"] = new(@"%LOCALAPPDATA%\Microsoft\Windows\WER", true, false, null),
        ["crash-dumps"] = new(@"%LOCALAPPDATA%\CrashDumps", false, false, null),
        ["update-downloads"] = new(@"%SystemRoot%\SoftwareDistribution\Download", true, true, null),
        ["delivery-optimization"] = new(@"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization", true, true, null),
        ["winre-agent"] = new(@"%SystemDrive%\$WinREAgent", false, true, null),
        ["codex-temp"] = new(@"%USERPROFILE%\.codex\tmp", true, false, "codex"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, CacheRule> CachePolicy =
        new Dictionary<string, CacheRule>(StringComparer.Ordinal)
    {
        ["npm"] = new("package", "npm_config_cache", @"%LOCALAPPDATA%\npm-cache", false, null, AllowDescendants: true),
        ["pnpm-store"] = new("package", "PNPM_HOME", @"%LOCALAPPDATA%\pnpm\store", true, "store", AllowDescendants: true),
        ["yarn-classic"] = new("package", "YARN_CACHE_FOLDER", @"%LOCALAPPDATA%\Yarn\Cache", false, null),
        ["yarn-berry"] = new("package", "YARN_GLOBAL_FOLDER", @"%LOCALAPPDATA%\Yarn\Berry", false, null),
        ["bun"] = new("package", "BUN_INSTALL_CACHE_DIR", @"%USERPROFILE%\.bun\install\cache", false, null),
        ["pip"] = new("package", "PIP_CACHE_DIR", @"%LOCALAPPDATA%\pip\Cache", false, null, AllowDescendants: true),
        ["uv"] = new("package", "UV_CACHE_DIR", @"%LOCALAPPDATA%\uv\cache", true, null, AllowDescendants: true),
        ["conda"] = new("package", null, @"%USERPROFILE%\.conda\pkgs", false, null),
        ["cargo-registry"] = new("package", "CARGO_HOME", @"%USERPROFILE%\.cargo\registry", false, "registry"),
        ["cargo-git"] = new("package", "CARGO_HOME", @"%USERPROFILE%\.cargo\git", false, "git"),
        ["go-mod"] = new("package", "GOMODCACHE", @"%USERPROFILE%\go\pkg\mod", false, null),
        ["go-build"] = new("build", "GOCACHE", @"%LOCALAPPDATA%\go-build", false, null, AllowDescendants: true),
        ["nuget"] = new("package", "NUGET_PACKAGES", @"%USERPROFILE%\.nuget\packages", false, null),
        ["gradle"] = new("build", "GRADLE_USER_HOME", @"%USERPROFILE%\.gradle\caches", false, "caches"),
        ["maven"] = new("package", "MAVEN_USER_HOME", @"%USERPROFILE%\.m2\repository", false, "repository"),
        ["playwright"] = new("browser", "PLAYWRIGHT_BROWSERS_PATH", @"%LOCALAPPDATA%\ms-playwright", false, null, AllowDescendants: true),
        ["puppeteer"] = new("browser", "PUPPETEER_CACHE_DIR", @"%USERPROFILE%\.cache\puppeteer", false, null, AllowDescendants: true),
        ["huggingface"] = new("model", "HF_HUB_CACHE", @"%USERPROFILE%\.cache\huggingface", false, null),
        ["ollama-models"] = new("model", "OLLAMA_MODELS", @"%USERPROFILE%\.ollama\models", false, null),
        ["lmstudio-models"] = new("model", null, @"%USERPROFILE%\.lmstudio\models", false, null),
        ["jetbrains-caches"] = new("editor", null, @"%LOCALAPPDATA%\JetBrains\*\caches", false, null),
        ["vscode-cache"] = new("editor", null, @"%APPDATA%\Code\Cache", false, null, AllowDescendants: true),
        ["cursor-cache"] = new("editor", null, @"%APPDATA%\Cursor\Cache", false, null, AllowDescendants: true),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly string[] RepositoryPolicy = [@"~\.codex\worktrees", @"~\.cursor\worktrees"];
    private static readonly FrozenSet<string> RequiredSkipNames =
        new[] { ".git", "node_modules", "target", "bin", "obj", ".venv", "venv", "dist", "build", "vendor", ".next", "__pycache__", ".gradle", ".m2" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}

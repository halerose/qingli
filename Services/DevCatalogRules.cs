using System.Collections.Immutable;
using System.Runtime.InteropServices;
using PurgeWin.Models;

namespace PurgeWin.Services;

public sealed record DevGlobalCacheRule(
    string Id, string TitleFr, string TitleEn, string Icon, SafetyLevel Level,
    string ExplainFr, string ExplainEn, ImmutableArray<string> Paths);

public sealed record DevProjectArtifactRule(
    string Folder, string ProjectType, string Icon, ImmutableArray<string> RootMarkers, SafetyLevel Level, string Reinstall);

/// UI-free source of truth for developer cache rules shared by DevScanner and
/// PermanentPolicy. Internal validation reads only private trusted path arrays;
/// public properties always return fresh copies so same-process
/// ImmutableCollectionsMarshal.AsArray tampering cannot poison the trusted rules.
public static class DevCatalogRules
{
    private sealed class TrustedGlobalCacheRule
    {
        private readonly string[] _paths;

        public string Id { get; }
        public string TitleFr { get; }
        public string TitleEn { get; }
        public string Icon { get; }
        public SafetyLevel Level { get; }
        public string ExplainFr { get; }
        public string ExplainEn { get; }

        public TrustedGlobalCacheRule(
            string id, string titleFr, string titleEn, string icon, SafetyLevel level,
            string explainFr, string explainEn, params string[] paths)
        {
            Id = id;
            TitleFr = titleFr;
            TitleEn = titleEn;
            Icon = icon;
            Level = level;
            ExplainFr = explainFr;
            ExplainEn = explainEn;
            _paths = [.. paths];
        }

        public ImmutableArray<string> CopyPaths()
        {
            var copy = new string[_paths.Length];
            Array.Copy(_paths, copy, _paths.Length);
            return ImmutableCollectionsMarshal.AsImmutableArray(copy);
        }
    }

    private sealed class TrustedProjectArtifactRule
    {
        private readonly string[] _rootMarkers;

        public string Folder { get; }
        public string ProjectType { get; }
        public string Icon { get; }
        public SafetyLevel Level { get; }
        public string Reinstall { get; }

        public TrustedProjectArtifactRule(
            string folder, string projectType, string icon, SafetyLevel level, string reinstall,
            params string[] rootMarkers)
        {
            Folder = folder;
            ProjectType = projectType;
            Icon = icon;
            Level = level;
            Reinstall = reinstall;
            _rootMarkers = [.. rootMarkers];
        }

        public ImmutableArray<string> CopyRootMarkers()
        {
            var copy = new string[_rootMarkers.Length];
            Array.Copy(_rootMarkers, copy, _rootMarkers.Length);
            return ImmutableCollectionsMarshal.AsImmutableArray(copy);
        }
    }

    private static readonly TrustedGlobalCacheRule[] GlobalCacheStore =
    [
        new("dev-npm", "Cache npm", "npm Cache", "nodedotjs", SafetyLevel.Safe,
            "Archive des paquets téléchargés par npm. Recréé automatiquement lors du prochain npm install.",
            "Downloaded package tarballs cached by npm. Rebuilt automatically on the next npm install.",
            ["%LOCALAPPDATA%\\npm-cache", "%APPDATA%\\npm-cache"]),
        new("dev-pnpm", "Store pnpm", "pnpm Store", "pnpm", SafetyLevel.Medium,
            "Store adressé par contenu de pnpm. Le nettoyer libère de l'espace mais les projets retéléchargeront leurs paquets.",
            "Content-addressed store used by pnpm. Cleaning frees space; projects will re-fetch packages when needed.",
            ["%LOCALAPPDATA%\\pnpm\\store", "%USERPROFILE%\\.local\\share\\pnpm\\store"]),
        new("dev-yarn", "Cache Yarn", "Yarn Cache", "yarn", SafetyLevel.Safe,
            "Archive globale des paquets Yarn. Les projets installés ne sont pas touchés.",
            "Global package archive cached by Yarn. Installed projects are untouched.",
            ["%LOCALAPPDATA%\\Yarn\\Cache"]),
        new("dev-bun", "Cache Bun", "Bun Cache", "bun", SafetyLevel.Safe,
            "Paquets mis en cache par le gestionnaire Bun.",
            "Packages cached by the Bun package manager.",
            ["%USERPROFILE%\\.bun\\install\\cache"]),
        new("dev-nuget-http", "Cache HTTP NuGet", "NuGet HTTP Cache", "dotnet", SafetyLevel.Safe,
            "Réponses et paquets temporaires téléchargés par NuGet / .NET SDK.",
            "Temporary HTTP responses and scratch packages downloaded by NuGet / .NET SDK.",
            ["%LOCALAPPDATA%\\NuGet\\v3-cache", "%LOCALAPPDATA%\\Temp\\NuGetScratch"]),
        new("dev-pip", "Cache pip (Python)", "pip Cache (Python)", "python", SafetyLevel.Safe,
            "Wheels et archives téléchargés par pip. Vos environnements virtuels restent intacts.",
            "Downloaded wheels and source archives cached by pip. Virtual environments stay intact.",
            ["%LOCALAPPDATA%\\pip\\Cache"]),
        new("dev-uv", "Cache uv (Python)", "uv Cache (Python)", "uv", SafetyLevel.Safe,
            "Cache de roues et d'environnements construit par uv.",
            "Wheel and environment cache managed by uv.",
            ["%LOCALAPPDATA%\\uv\\cache"]),
        new("dev-gradle", "Caches Gradle", "Gradle Caches", "gradle", SafetyLevel.Safe,
            "Artefacts et wrappers compilés par Gradle. Le prochain build retéléchargera le nécessaire.",
            "Compiled artifacts and wrappers cached by Gradle. Re-downloaded on next build.",
            ["%USERPROFILE%\\.gradle\\caches", "%USERPROFILE%\\.gradle\\daemon"]),
        new("dev-cargo", "Cache Cargo (Rust)", "Cargo Registry Cache", "rust", SafetyLevel.Safe,
            "Crates téléchargées depuis crates.io dans ~/.cargo/registry/cache.",
            "Crates downloaded from crates.io in ~/.cargo/registry/cache.",
            ["%USERPROFILE%\\.cargo\\registry\\cache"]),
        new("dev-go", "Cache de build Go", "Go Build Cache", "go", SafetyLevel.Safe,
            "Objets compilés par Go (go-build). Reconstruits au prochain go build.",
            "Compiled build artifacts cached by Go (go-build). Rebuilt on next go build.",
            ["%LOCALAPPDATA%\\go-build"]),
        new("dev-playwright", "Navigateurs Playwright", "Playwright Browsers", "playwright", SafetyLevel.Medium,
            "Binaires Chromium, Firefox et WebKit téléchargés pour les tests Playwright.",
            "Chromium, Firefox, and WebKit browser binaries downloaded for Playwright testing.",
            ["%LOCALAPPDATA%\\ms-playwright"]),
        new("dev-vscode", "VS Code (CachedData & VSIX)", "VS Code (CachedData & VSIX)", "electron", SafetyLevel.Safe,
            "Bytecode V8 mis en cache et archives d'extensions déjà installées de Visual Studio Code.",
            "Cached V8 bytecode and already-installed extension VSIXs for Visual Studio Code.",
            ["%APPDATA%\\Code\\CachedData", "%APPDATA%\\Code\\CachedExtensionVSIXs", "%APPDATA%\\Code\\Cache", "%APPDATA%\\Code\\GPUCache"]),
        new("dev-cursor", "Cursor (CachedData & Cache)", "Cursor (CachedData & Cache)", "cursor", SafetyLevel.Safe,
            "Cache de rendu et bytecode de l'éditeur Cursor. Vos réglages et index restent intacts.",
            "Renderer cache and V8 bytecode for Cursor. Your settings and indexes remain untouched.",
            ["%APPDATA%\\Cursor\\CachedData", "%APPDATA%\\Cursor\\CachedExtensionVSIXs", "%APPDATA%\\Cursor\\Cache", "%APPDATA%\\Cursor\\GPUCache"]),
        new("dev-jetbrains", "Caches JetBrains IDEs", "JetBrains IDE Caches", "jetbrains", SafetyLevel.Safe,
            "Index et caches locaux d'IntelliJ, Rider, WebStorm ou PyCharm.",
            "Local indexes and caches for IntelliJ, Rider, WebStorm, or PyCharm.",
            ["%LOCALAPPDATA%\\JetBrains\\*\\caches", "%LOCALAPPDATA%\\JetBrains\\*\\index"]),
        new("dev-composer", "Cache Composer (PHP)", "Composer Cache (PHP)", "composer", SafetyLevel.Safe,
            "Archives de paquets PHP mises en cache par Composer.",
            "PHP package archives cached by Composer.",
            ["%LOCALAPPDATA%\\Composer\\cache"]),
    ];

    private static readonly TrustedProjectArtifactRule[] ProjectArtifactStore =
    [
        new("node_modules", "Node.js", "nodedotjs", SafetyLevel.Safe, "npm install / pnpm install / yarn", ["package.json"]),
        new(".next", "Next.js", "nextdotjs", SafetyLevel.Safe, "npm run build", ["package.json"]),
        new(".nuxt", "Nuxt", "nodedotjs", SafetyLevel.Safe, "npm run build", ["nuxt.config.ts", "nuxt.config.js"]),
        new(".svelte-kit", "SvelteKit", "nodedotjs", SafetyLevel.Safe, "npm run build", ["package.json"]),
        new(".astro", "Astro", "nodedotjs", SafetyLevel.Safe, "npm run build", ["package.json"]),
        new(".turbo", "Turborepo", "turbo", SafetyLevel.Safe, "npx turbo build", ["package.json"]),
        new("target", "Rust", "rust", SafetyLevel.Safe, "cargo build", ["Cargo.toml"]),
        new(".venv", "Python venv", "python", SafetyLevel.Medium, "uv venv / python -m venv .venv", ["pyproject.toml", "requirements.txt"]),
        new("venv", "Python venv", "python", SafetyLevel.Medium, "python -m venv venv", ["pyproject.toml", "requirements.txt"]),
        new(".pytest_cache", "Pytest", "python", SafetyLevel.Safe, "pytest", ["pyproject.toml", "requirements.txt"]),
        new(".gradle", "Gradle", "gradle", SafetyLevel.Safe, "gradlew build", ["build.gradle", "build.gradle.kts"]),
    ];

    public static ImmutableArray<DevGlobalCacheRule> GlobalCaches => CreateGlobalCaches();
    public static ImmutableArray<DevProjectArtifactRule> ProjectArtifacts => CreateProjectArtifacts();

    internal static ImmutableArray<DevGlobalCacheRule> TrustedGlobalCachesSnapshot() => CreateGlobalCaches();

    private static ImmutableArray<DevGlobalCacheRule> CreateGlobalCaches()
    {
        var copy = new DevGlobalCacheRule[GlobalCacheStore.Length];
        for (int i = 0; i < copy.Length; i++)
        {
            var rule = GlobalCacheStore[i];
            copy[i] = new DevGlobalCacheRule(
                rule.Id, rule.TitleFr, rule.TitleEn, rule.Icon, rule.Level,
                rule.ExplainFr, rule.ExplainEn, rule.CopyPaths());
        }
        return ImmutableCollectionsMarshal.AsImmutableArray(copy);
    }

    private static ImmutableArray<DevProjectArtifactRule> CreateProjectArtifacts()
    {
        var copy = new DevProjectArtifactRule[ProjectArtifactStore.Length];
        for (int i = 0; i < copy.Length; i++)
        {
            var rule = ProjectArtifactStore[i];
            copy[i] = new DevProjectArtifactRule(
                rule.Folder, rule.ProjectType, rule.Icon, rule.CopyRootMarkers(), rule.Level, rule.Reinstall);
        }
        return ImmutableCollectionsMarshal.AsImmutableArray(copy);
    }
}

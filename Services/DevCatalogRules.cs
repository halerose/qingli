using System.Collections.Immutable;
using PurgeWin.Models;

namespace PurgeWin.Services;

public sealed record DevGlobalCacheRule(
    string Id, string TitleFr, string TitleEn, string Icon, SafetyLevel Level,
    string ExplainFr, string ExplainEn, ImmutableArray<string> Paths);

public sealed record DevProjectArtifactRule(
    string Folder, string ProjectType, string Icon, ImmutableArray<string> RootMarkers, SafetyLevel Level, string Reinstall);

/// UI-free source of truth for developer cache rules shared by DevScanner and
/// PermanentPolicy.
public static class DevCatalogRules
{
    public static ImmutableArray<DevGlobalCacheRule> GlobalCaches { get; } =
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

    public static ImmutableArray<DevProjectArtifactRule> ProjectArtifacts { get; } =
    [
        new("node_modules", "Node.js", "nodedotjs", ["package.json"], SafetyLevel.Safe, "npm install / pnpm install / yarn"),
        new(".next", "Next.js", "nextdotjs", ["package.json"], SafetyLevel.Safe, "npm run build"),
        new(".nuxt", "Nuxt", "nodedotjs", ["nuxt.config.ts", "nuxt.config.js"], SafetyLevel.Safe, "npm run build"),
        new(".svelte-kit", "SvelteKit", "nodedotjs", ["package.json"], SafetyLevel.Safe, "npm run build"),
        new(".astro", "Astro", "nodedotjs", ["package.json"], SafetyLevel.Safe, "npm run build"),
        new(".turbo", "Turborepo", "turbo", ["package.json"], SafetyLevel.Safe, "npx turbo build"),
        new("target", "Rust", "rust", ["Cargo.toml"], SafetyLevel.Safe, "cargo build"),
        new(".venv", "Python venv", "python", ["pyproject.toml", "requirements.txt"], SafetyLevel.Medium, "uv venv / python -m venv .venv"),
        new("venv", "Python venv", "python", ["pyproject.toml", "requirements.txt"], SafetyLevel.Medium, "python -m venv venv"),
        new(".pytest_cache", "Pytest", "python", ["pyproject.toml", "requirements.txt"], SafetyLevel.Safe, "pytest"),
        new(".gradle", "Gradle", "gradle", ["build.gradle", "build.gradle.kts"], SafetyLevel.Safe, "gradlew build"),
    ];
}

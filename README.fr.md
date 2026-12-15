<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge — Libérez votre PC Windows en toute sécurité. Nettoyeur natif WinUI 3 multi-disques pour caches, outils de dev et fichiers volumineux.">
</p>

<p align="center">
  <a href="./README.md">English</a> · <strong>Français</strong> · <a href="./README.zh-CN.md">简体中文</a> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ Télécharger depuis GitHub Releases</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Plateforme-Windows%2010%20%2F%2011%20(x64%20%26%20ARM64)-6B4DE6?style=flat-square" alt="Plateforme : Windows 10/11">
  <img src="https://img.shields.io/badge/Interface-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="Interface : WinUI 3 .NET 10">
  <img src="https://img.shields.io/badge/S%C3%A9curit%C3%A9-Corbeille%20par%20d%C3%A9faut-1F7A35?style=flat-square" alt="Sécurité : Corbeille par défaut">
  <img src="https://img.shields.io/badge/Confidentialit%C3%A9-Z%C3%A9ro%20t%C3%A9l%C3%A9m%C3%A9trie-2E2D2B?style=flat-square" alt="Confidentialité : zéro télémétrie">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/Licence-MIT-ECEAE6?style=flat-square" alt="Licence : MIT"></a>
</p>

---

## Aperçu réel de l'application

<p align="center">
  <img src="./Assets/readme/screenshot-overview-fr.png" width="100%" alt="Vue d'ensemble de Purge en français (mode sombre) avec analyse multi-disques">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-overview-light.png" width="49%" alt="Purge en mode clair">
  <img src="./Assets/readme/screenshot-devtools-dark.png" width="49%" alt="Outils de développement dans Purge">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-uninstaller-grid-dark.png" width="49%" alt="Désinstallateur Purge en vue Grille avec extraction d'icônes natives">
  <img src="./Assets/readme/screenshot-uninstaller-list-dark.png" width="49%" alt="Désinstallateur Purge en vue Liste avec détails de stockage">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-treemap-dark.png" width="49%" alt="Carte Treemap Tout le reste dans Purge">
  <img src="./Assets/readme/screenshot-settings-dark.png" width="49%" alt="Réglages de Purge avec thèmes Clair, Sombre, Système et choix de langue">
</p>

---

## Qu'est-ce que Purge ?

**Purge** est un analyseur d'espace disque, nettoyeur de caches système et nettoyeur d'artefacts de développement natif **WinUI 3** pour **Windows 11 et Windows 10**. Il inspecte tous vos disques locaux (`C:`, `D:`, `E:`, ou l'ensemble des disques combinés) et répartit l'espace récupérable en cinq catégories claires — accompagnées d'une carte proportionnelle (Treemap) de tout le reste de votre PC.

Chaque élément est documenté en langage clair pour expliquer son rôle et l'effet de son nettoyage. **Par défaut, les éléments nettoyés sont envoyés dans la Corbeille de Windows.** Le déplacement ne libère pas immédiatement d'espace disque. L'option de vidage définitif exige une activation explicite et concerne aussi les anciens éléments de la Corbeille dans le périmètre sélectionné.

---

## Pourquoi Purge est différent

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Architecture de sécurité de Purge en 3 étapes : Analyse parallèle multi-disques, Liste blanche stricte, Déplacement vers la Corbeille">
</p>

| Principe | Garantie technique |
| :--- | :--- |
| **Corbeille par défaut** | Utilise l'API native Windows Shell `SHFileOperationW` (`FOF_ALLOWUNDO`) afin que chaque fichier ou dossier nettoyé puisse être restauré depuis la Corbeille à tout moment. |
| **Liste blanche stricte (Allowlist)** | Seuls les emplacements vérifiés dans [`windows-cache-catalog.json`](./Resources/windows-cache-catalog.json) sont éligibles au nettoyage sûr en un clic. Les mots de passe, sessions, cookies et clés SSH/GPG ne sont jamais touchés. |
| **Analyse & sélecteur multi-disques** | Analysez tous vos disques (`Tous les disques`) simultanément ou basculez d'un clic entre vos disques individuels (`C:`, `D:`, `E:`). |
| **Conçu pour les développeurs** | Détecte les caches globaux (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `JetBrains`, `VS Code`, `Cursor`) et les dossiers de build (`node_modules`, `target`, `.next`, `.nuxt`, `.venv`, émulateurs Android AVD et worktrees IA à vérifier). Les worktrees Git encore enregistrés, modifiés ou non vérifiables sont protégés. |
| **Désinstallateur avec icônes natives** | Extraction d'icônes haute résolution (catalogue de 83+ applications de marque + Registre Windows + raccourcis Démarrer), bascule Grille (`[ ⊞ ]`) et Liste (`[ ≡ ]`), tri dynamique (`Plus volumineux`, `Moins volumineux`, `Nom A-Z`), et dialogue lançant le désinstalleur enregistré sous Windows. |
| **Exécution en arrière-plan (Zone de notification)** | Se réduit proprement dans la zone de notification système Windows (`Shell_NotifyIconW`) pour un accès rapide et une surveillance discrète. |
| **Respect de OneDrive & des liens NTFS** | Ne traverse jamais les jonctions ou liens symboliques NTFS et permet de libérer l'espace local des fichiers OneDrive (`attrib +U -P`) tout en les conservant dans le cloud. |
| **Confidentialité et langues** | Nettoyage local sans télémétrie. Choix **Français / English / 简体中文** dans les réglages et thèmes **Clair / Sombre / Système**. |

---

## Comparatif avec les nettoyeurs traditionnels sous Windows

| Fonctionnalité | **Purge** | CCleaner | BleachBit | WinDirStat / WizTree | `npkill` |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Déplacement vers la Corbeille par défaut** | **Oui** | Non | Non | Manuel | Non (`rm -rf`) |
| **Caches de développement & `node_modules` / `target` / `NuGet`** | **Oui** | Non | Partiel | Manuel | `node_modules` seul |
| **Modèles IA locaux (`Ollama`, `LM Studio`, Hugging Face `.gguf`)** | **Oui** | Non | Non | Manuel | Non |
| **Carte Treemap interactive proportionnelle** | **Oui** | Non | Non | Oui | Non |
| **Détecteur de doublons cryptographique SHA-256** | **Oui** | Payant | Non | Non | Non |
| **Détecteur de restes orphelins `%APPDATA%`** | **Oui** | Non | Non | Non | Non |
| **Extraction d'icônes d'apps & feuille de révision** | **Oui** | Non | Non | Non | Non |
| **Barre de sélection multi-disques (`Tous`, `C:`, `E:`)** | **Oui** | Partiel | Non | Oui | Non |
| **Surveillance dans la zone de notification (Tray)** | **Oui** | Oui (Adware) | Non | Non | Non |
| **100 % Open Source, sans pub, zéro télémétrie** | **Oui (MIT)** | Non | Oui | Oui / Non | Oui |

---

## Modules et carte Treemap

1. **Vue d'ensemble et carte du disque** — Barre de stockage à 7 segments Okabe-Ito à fort contraste sur tous vos disques. **Explorer l'espace disque** ouvre une carte proportionnelle en lecture seule avec les catégories *Géré dans les apps*, *Vos fichiers*, *Profils et données d'apps* et *Géré par Windows*.
2. **Caches d'applications** — Caches de navigateurs (Chrome, Edge, Brave, Opera, Firefox), caches graphiques DirectX / GPU (NVIDIA, AMD, Intel), fichiers temporaires Windows et rapports d'erreur, Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, et programmes d'installation Electron en attente.
3. **Outils de développement** — Caches de paquets globaux, artefacts de build filtrables par ancienneté (`Tous`, `> 30j`, `> 90j`, `> 180j`), émulateurs Android Studio AVD et dossiers de worktrees d'agents IA avec vérification Git préalable (aucune suppression directe d'un worktree enregistré ou modifié).
4. **Fichiers volumineux, modèles IA & Doublons** — Analyse multi-threadée (`>= 5 Mo`) avec filtres thématiques (*Vidéos*, *Archives*, *Images disque*, *Machines virtuelles*, *Modèles IA* tels qu'Ollama, LM Studio ou Hugging Face `.gguf`/`.safetensors`, *OneDrive*, et détection des doublons en deux passes avec bouton **Garder un seul exemplaire**).
5. **Désinstallateur, restes orphelins & outils CLI** — Analyse des logiciels installés avec extraction de leurs icônes réelles, affichage en Grille (`AppTile`) ou Liste (`AppListRow`), tri par taille et nom, détection des dossiers orphelins dans `%APPDATA%` et `%LOCALAPPDATA%`, inventaire des exécutables CLI (`.cargo\bin`, `go\bin`, `.dotnet\tools`, `scoop\shims`), et dialogue de confirmation déplaçant les données vers la Corbeille.
6. **Applications au démarrage et maintenance système** — Consultez les entrées de démarrage de l'utilisateur et du système, les raccourcis des dossiers de démarrage et les tâches des applications empaquetées. Activez ou désactivez les entrées prises en charge. Windows demande une autorisation administrateur pour les modifications système lorsque nécessaire. L'analyse ignore les dossiers de démarrage situés sur un chemin UNC ou un lecteur réseau mappé. Les entrées du registre pointant vers le réseau restent visibles avec une icône générique et leurs cibles sont ignorées par l'analyse.

### Vérification et résultats du nettoyage

Pour un nettoyage manuel des fichiers temporaires personnels (`%TEMP%`), la confirmation vérifie les fichiers un par un. Elle indique la taille relevée, le nombre et la taille estimés des fichiers à déplacer vers la Corbeille et les éléments qui devraient rester. Le panneau de progression affiche la phase en cours et le nombre d'éléments traités. Le résultat et l'historique indiquent pourquoi certains éléments ont été conservés ou ignorés.

---

## Télécharger ou compiler depuis les sources

### Option 1 — Installateurs Windows (`Setup.exe`)

Connectez-vous à GitHub avec un compte autorisé à accéder aux [versions de ce dépôt](https://github.com/halerose/qingli/releases). Ouvrez la dernière version et choisissez, sous **Assets**, l'installateur adapté à votre appareil.

Si vous utilisez la version v1.0.15, installez manuellement la [v1.1.0](https://github.com/halerose/qingli/releases/tag/v1.1.0) pour rétablir les mises à jour intégrées. Ouvrez ensuite **À propos → Accès à GitHub** et enregistrez un jeton GitHub à granularité fine limité à `halerose/qingli`, avec l’autorisation **Contents** en lecture seule. Une fois l'accès configuré, l’application vérifie par défaut la dernière version stable du dépôt au démarrage. Vous choisissez quand télécharger puis redémarrer pour l’installer.

| Architecture | Nom de l'installateur | Systèmes cibles |
| :--- | :--- | :--- |
| **x64 (64 bits)** | `Purge-<version>-win-x64-Setup.exe` | PC Windows 10/11 Intel et AMD 64 bits |
| **ARM64** | `Purge-<version>-win-arm64-Setup.exe` | Snapdragon X Elite / Plus, Surface Pro, Windows on ARM |
| **x86 (32 bits)** | `Purge-<version>-win-x86-Setup.exe` | Systèmes et machines virtuelles Windows 32 bits |

Pour mettre à jour une installation existante, faites un clic droit sur l'icône Purge dans la zone de notification Windows, puis choisissez **Quitter Purge**. Lancez l'installateur avec la même architecture et le même mode d'installation (utilisateur actuel ou tous les utilisateurs). L'installateur réutilise le dossier existant. Les réglages et l'historique restent dans `%LOCALAPPDATA%\Purge`.

### Option 2 — Compiler depuis les sources

- **Windows 10** (build 19041+) ou **Windows 11** (x64 ou ARM64)
- **.NET 10 SDK** (`10.0.100` ou plus récent)

```powershell
# Cloner le dépôt
git clone https://github.com/halerose/qingli.git
cd qingli

# Compiler le projet (x64)
dotnet build PurgeWin.csproj -p:Platform=x64

# Lancer Purge
dotnet run --project PurgeWin.csproj -p:Platform=x64
```

### Options en ligne de commande

| Paramètre | Description |
| :--- | :--- |
| *(aucun)* | Lance l'interface graphique native WinUI 3 complète. |
| `--scheduled-clean` | Mode en arrière-plan du Planificateur de tâches Windows. Respecte les disques sélectionnés et les exclusions. Les cibles admissibles peuvent inclure les fichiers temporaires personnels (`%TEMP%`) et les caches globaux de développement. Les fichiers vont dans la Corbeille par défaut. Si le vidage automatique est activé et que des éléments ont été déplacés, la Corbeille du périmètre sélectionné est vidée définitivement, anciens éléments compris. |
| `--selftest` | Exécute une passe d'auto-vérification complète de tous les scanners, onglets, thèmes et langues, puis quitte avec le code `0`. |

---

## Raccourcis clavier

| Raccourci | Action |
| :--- | :--- |
| `Ctrl + R` | Analyser la catégorie active |
| `Ctrl + Shift + R` | Analyser toutes les catégories sur les disques actifs |
| `Ctrl + 1` … `Ctrl + 5` | Basculer entre *Vue d'ensemble*, *Caches*, *Outils de dev*, *Fichiers volumineux* et *Désinstallateur* |

---

## Licence

Distribué sous [Licence MIT](./LICENSE).

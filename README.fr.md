<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge — Libérez votre PC Windows en toute sécurité. Nettoyeur natif WinUI 3 multi-disques pour caches, outils de dev et fichiers volumineux.">
</p>

<p align="center">
  <a href="./README.md">English</a> · <strong>Français</strong> · <a href="./README.zh-CN.md">简体中文</a> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ Télécharger depuis GitHub Releases</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Plateforme-Windows%2010%20%2F%2011%20(x64%2C%20ARM64%2C%20x86)-6B4DE6?style=flat-square" alt="Plateforme : Windows 10/11">
  <img src="https://img.shields.io/badge/Interface-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="Interface : WinUI 3 .NET 10">
  <img src="https://img.shields.io/badge/S%C3%A9curit%C3%A9-Corbeille%20par%20d%C3%A9faut-1F7A35?style=flat-square" alt="Sécurité : Corbeille par défaut">
  <img src="https://img.shields.io/badge/Confidentialit%C3%A9-Z%C3%A9ro%20t%C3%A9l%C3%A9m%C3%A9trie-2E2D2B?style=flat-square" alt="Confidentialité : zéro télémétrie">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/Licence-MIT-ECEAE6?style=flat-square" alt="Licence : MIT"></a>
</p>

---

## Consulter l’espace disque

Les captures utilisent des données de démonstration.

1. Choisissez un disque dans **Vue d'ensemble**. La jauge indique l’espace utilisé et l’espace libre. Par défaut, **Nettoyage sûr estimé** indique la taille totale des fichiers pouvant être nettoyés en toute sécurité. Les fichiers placés dans la Corbeille occupent toujours de l’espace.

   ![Vue d'ensemble de Purge avec le disque sélectionné et son espace utilisé et disponible](./Assets/readme/screenshot-overview-fr.png)

2. Dans la section **Vérifier** de la barre latérale, sélectionnez **Carte du disque**. Sélectionnez la tuile d’un dossier pour voir ce qui occupe de l’espace à l’intérieur.

   ![Carte du disque sélectionnée dans la section Vérifier, avec la recherche et le filtre au-dessus de la carte](./Assets/readme/screenshot-treemap-fr.png)

3. Si la tuile **Autres éléments** apparaît, sélectionnez-la pour voir les petits fichiers et dossiers regroupés. Survolez la tuile pour obtenir un aperçu.

---

## Qu'est-ce que Purge ?

**Purge** est un analyseur d'espace disque, nettoyeur de caches système et nettoyeur d'artefacts de développement natif **WinUI 3** pour **Windows 11 et Windows 10**. Il inspecte tous vos disques locaux et amovibles (`C:`, `D:`, `E:`, ou l'ensemble des disques combinés), résume dans la vue d'ensemble l'espace récupérable (caches d'apps, outils de dev, fichiers volumineux, OneDrive, applications installées et restes, optimisation et démarrage) et propose une **Carte du disque** proportionnelle distincte pour parcourir la taille des dossiers sur les disques sélectionnés.

Chaque élément est documenté en langage clair pour expliquer son rôle et l'effet de son nettoyage. **Par défaut, les éléments nettoyés sont envoyés dans la Corbeille de Windows (mode prudent).** Un sélecteur segmenté en haut de la zone principale peut activer le **mode sûr** pour la session en cours uniquement : après une confirmation irréversible distincte, seuls les caches sûrs de la liste blanche positive compilée sont supprimés définitivement directement, sans passer par la Corbeille, et le mode prudent ne fait jamais appel à la suppression définitive. Les fichiers volumineux, OneDrive, le désinstalleur ainsi que le nettoyage rapide de la notification, de l’accueil et le nettoyage planifié restent toujours limités à la Corbeille dans les deux modes. Le déplacement ne libère pas immédiatement d'espace disque. Le vidage de la Corbeille est toujours une action manuelle distincte ; depuis un résultat du mode prudent, **Vider la Corbeille pour libérer de l’espace** n’est proposé que si ce résultat a déplacé des éléments et reste strictement lié aux racines de volumes enregistrées sur ce résultat. Les résultats et l’historique distinguent la taille logique estimée de la variation mesurée de l’espace libre sur les disques cibles (influencée par les écritures concurrentes, la compression et la libération différée).

---

## Pourquoi Purge est différent

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Architecture de sécurité de Purge en 3 étapes : Analyse multi-disques par périmètre, Liste blanche stricte, Déplacement vers la Corbeille">
</p>

| Principe | Garantie technique |
| :--- | :--- |
| **Corbeille par défaut** | Utilise la Corbeille de Windows par défaut. L’ancienne option **Vider la Corbeille après nettoyage** est retirée ; le vidage de la Corbeille reste toujours une action manuelle distincte. Le nettoyage rapide de la zone de notification, celui de l’accueil et le nettoyage planifié déplacent uniquement des éléments vers la Corbeille et ne vident jamais la Corbeille. |
| **Mode sûr optionnel pour la session** | Le sélecteur de mode en haut active le mode sûr uniquement pour la session en cours. Seule la liste blanche positive compilée est supprimée définitivement, après une confirmation irréversible explicite qui annule par défaut ; les éléments autorisés et les éléments ignorés par la politique sont listés avant confirmation. Le mode prudent ne référence jamais le moteur de suppression définitive, et les fichiers volumineux, OneDrive, le désinstalleur, la notification, l’accueil et le nettoyage planifié restent limités à la Corbeille. |
| **Liste blanche stricte (Allowlist)** | Le nettoyage sûr en un clic ne prend que les entrées du catalogue marquées « Sûr à nettoyer » (jamais les caches GPU/DirectX réservés au nettoyage manuel) ainsi que les caches globaux de développement marqués sûrs. Vérifiez les autres éléments pris en charge avant de confirmer. Le catalogue cible les dossiers de cache. Purge bloque les dossiers de clés SSH/GPG et les coffres d’identifiants connus. |
| **Analyse & périmètre multi-disques** | Analysez tous les disques fixes et amovibles (**Tous les disques**) en une fois ou basculez vers un disque précis (`C:`, `D:`, `E:`) dans **Vue d'ensemble** ou avec le sélecteur de disque des pages d’analyse comme **Carte du disque**. Ce choix s’applique aux résultats, au nettoyage et aux actions de Purge sur la Corbeille. |
| **Conçu pour les développeurs** | Détecte les caches globaux (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `Composer`, `Playwright`, `JetBrains`, `VS Code`, `Cursor`) et les artefacts de build (`node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle`, `.pytest_cache`), ainsi que les AVD Android et les worktrees d'agents IA. Les worktrees Git enregistrés, modifiés ou non vérifiables sont protégés. |
| **Désinstallateur avec icônes natives** | Extraction d'icônes depuis le Registre Windows, le dossier d'installation et les raccourcis du menu Démarrer, avec un catalogue d’icônes de marque en secours. Affichez les applications en grille ou en liste, lancez une recherche ou triez par **Taille (décroissante)**, **Taille (croissante)** ou **Nom (A à Z)**. Un écran de vérification précède la désinstallation simple ou par lots. |
| **Exécution en arrière-plan (Zone de notification)** | La fermeture de la fenêtre laisse Purge actif dans la zone de notification Windows (`Shell_NotifyIconW`), avec un accès rapide aux analyses, au nettoyage sûr, à la Corbeille et aux principales pages. Le nettoyage rapide sûr déplace uniquement vers la Corbeille ; sans résultat d’analyse valide, il ouvre la fenêtre principale et attend une analyse. Choisissez **Quitter Purge** dans le menu de la zone de notification pour quitter. |
| **Respect de OneDrive & des liens NTFS** | Ne traverse jamais les jonctions ou liens symboliques NTFS et permet de libérer l'espace local des fichiers OneDrive (`attrib +U -P`) tout en les conservant dans le cloud. |
| **Confidentialité et langues** | Le nettoyage s’effectue localement, sans télémétrie. Purge utilise GitHub pour vérifier et télécharger les mises à jour. Choix **Français / English / 简体中文** dans les réglages et thèmes **Système / Clair / Sombre**. |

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

## Modules et carte du disque

1. **Vue d'ensemble et carte du disque** — **Vue d'ensemble** résume l’occupation des disques et les estimations par catégorie. **Carte du disque** présente les dossiers et fichiers analysés sur une carte en lecture seule, avec une recherche et un filtre par catégorie.
2. **Caches d'applications** — Caches de navigateurs (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), caches de shaders DirectX et de pilotes graphiques (nettoyage manuel uniquement), fichiers temporaires Windows, cache de téléchargement Windows Update, cache Internet, vidages de plantage et rapports d'erreur, ainsi que les caches de Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia et les programmes de mise à jour Electron en attente. Filtres : *Tout*, *Sûr à nettoyer*, *À vérifier* et *Nettoyage manuel*.
3. **Outils de développement** — Caches globaux d'outils (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor), artefacts de build tels que `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle` et `.pytest_cache`, émulateurs Android Studio AVD et dossiers de worktrees d'agents IA (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protégés lorsque Git les signale enregistrés, modifiés ou non vérifiables. L'ancienneté minimale des artefacts de projet se règle dans **Réglages → Ancienneté des artefacts de projets** (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*). Filtres de la page : *Tout*, *Caches globaux*, *Projets de dev*, *Émulateurs Android* et *Worktrees IA*.
4. **Fichiers volumineux, modèles IA et doublons** — Analyse en arrière-plan des dossiers utilisateur courants et des dossiers à la racine des disques non système (`>= 5 Mo`, avec des seuils de taille jusqu'à `> 1 Go` et les filtres d'âge *Tout âge*, *> 30 jours*, *> 90 jours* et *> 1 an*). Catégories : *Vidéos*, *Audio*, *Images*, *Documents*, *Archives*, *Images disque*, *Machines virtuelles*, *Modèles IA* (Ollama, LM Studio, Hugging Face, GPT4All, Jan), *OneDrive* et *Doublons*. La détection des doublons regroupe par taille, compare une empreinte partielle puis vérifie le SHA-256 complet ; utilisez **Garder un exemplaire de chaque**, et les doublons sélectionnés sont revérifiés par rapport à l'exemplaire conservé avant déplacement.
5. **Désinstallateur, restes orphelins et outils CLI** — Inspecte les applications installées avec extraction de leurs icônes, vues Grille et Liste, tri par **Taille (décroissante)**, **Taille (croissante)** ou **Nom (A à Z)**, recherche et désinstallation simple ou par lots. Il repère les dossiers `%LOCALAPPDATA%` / `%APPDATA%` potentiellement orphelins, liste les outils installés par **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`) et **uv** (`%APPDATA%\uv\tools`), et affiche une feuille de révision avant de lancer les désinstalleurs enregistrés ou de déplacer les restes et outils sélectionnés vers la Corbeille.
6. **Optimisation : applications au démarrage et maintenance système** — La page **Optimisation** comporte deux onglets. *Applications au démarrage* inspecte les entrées de démarrage utilisateur et système, les raccourcis des dossiers de démarrage et les tâches des applications empaquetées ; les entrées prises en charge peuvent être activées ou désactivées sur place et Windows demande une autorisation administrateur pour les modifications système. L'analyse ignore les dossiers de démarrage sur un chemin UNC ou un lecteur réseau mappé ; les entrées du registre pointant vers le réseau restent visibles avec une icône générique et leurs cibles ne sont pas lues. *Maintenance système* propose des tâches sûres : **Vider le cache DNS Windows**, **Régénérer le cache de miniatures de l'Explorateur**, **Nettoyer le cache local du Microsoft Store** et **Purger les installeurs de mises à jour obsolètes**.
7. **OneDrive** — Affiché dans la barre latérale lorsqu'un dossier OneDrive est détecté. Il liste les fichiers OneDrive d'au moins 1 Mo selon leur état *Sur ce PC*, *En ligne* ou *Épinglés*, affiche une barre de répartition local / épinglé / cloud, permet de passer des fichiers locaux en ligne uniquement (`attrib +U -P`) pour libérer de l'espace sans les supprimer de OneDrive, et peut déplacer les fichiers sélectionnés vers la Corbeille.

### Réglages et automatisation

- **Apparence & Langue** — Thème Système, Clair ou Sombre ; interface English, Français ou 简体中文. La barre latérale propose aussi des boutons rapides pour le thème et la langue. L’effet de verre liquide s’applique à la barre latérale, au sélecteur de disque, aux onglets et aux interrupteurs. Les animations de sélection, d’appui et d’ouverture des menus suivent le réglage de Windows.
- **Automatisation & Projets** — Lancer au démarrage de Windows, Nettoyage automatique sécurisé (Désactivé, Chaque semaine, Chaque mois ou Chaque trimestre ; exécute `--scheduled-clean` via la tâche planifiée `PurgeSafeCleanup`), Ancienneté des artefacts de projets (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*), Vérifier les mises à jour au démarrage et Dossiers de projets personnalisés analysés par Outils de dev.
- **Corbeille** — Le nettoyage déplace les éléments vers la Corbeille par défaut (mode prudent). Le mode sûr s’active uniquement pour la session en cours et ne supprime définitivement que les caches sûrs de la liste blanche après une confirmation distincte ; le changement de mode est bloqué pendant une analyse ou un nettoyage et réinitialise les filtres et sélections. Le menu **Gérer la Corbeille** permet de l’ouvrir dans Windows, de restaurer des éléments ou de vider manuellement le périmètre sélectionné après confirmation. En mode sûr, la page Caches d’applications désactive l’onglet **À vérifier** et exclut les lignes hors liste blanche, tandis qu’Outils de dev n’autorise que les caches globaux de la liste blanche ; les fichiers volumineux, OneDrive et le désinstalleur conservent leur sémantique Corbeille ou désinstalleur officiel. L’ancienne option **Vider la Corbeille après nettoyage** a été retirée ; après la mise à jour, la clé retirée présente dans les anciens fichiers de réglages est ignorée, tous les autres réglages restent inchangés, et elle ne déclenche jamais de vidage automatique ni de suppression définitive.
- **Historique des nettoyages** — Conserve les 100 derniers nettoyages avec la taille logique estimée et la variation mesurée de l’espace libre des disques cibles (si disponible), et permet de rouvrir le détail des éléments conservés, ignorés ou en échec (jusqu’à 50 entrées par liste de détails, par exemple les éléments déplacés, ignorés ou en échec).
- **Dossiers exclus & Maintenance** — Gérez les chemins exclus. **Désinstaller Purge...** supprime l’entrée de démarrage et la tâche planifiée, puis déplace les données locales de Purge vers la Corbeille. Utilisez la fonction de désinstallation de Windows pour supprimer l’application installée.

### Vérification et résultats du nettoyage

Pour un nettoyage manuel des fichiers temporaires personnels (`%TEMP%`), la confirmation vérifie les fichiers un par un. Elle indique la taille relevée, le nombre et la taille estimés des fichiers à déplacer vers la Corbeille et les éléments qui devraient rester. Le mode sûr affiche à la place une confirmation irréversible distincte qui annule par défaut, avertit en ambre (jamais en vert) et liste les cibles autorisées ainsi que les éléments ignorés par la politique. Le panneau de progression affiche la phase en cours et le nombre d'éléments traités, en distinguant le déplacement vers la Corbeille de la suppression définitive. Le résultat distingue les éléments déplacés ou supprimés définitivement, ignorés et en échec, ainsi que la taille logique estimée ou supprimée et la variation mesurée de l’espace libre sur les disques cibles (influencée par les écritures concurrentes, la compression et la libération différée) ; pour les résultats du mode prudent ayant déplacé des éléments, il affiche aussi un rappel honnête de restauration et **Vider la Corbeille pour libérer de l’espace**, lié uniquement aux racines de volumes de ce résultat et revérifiant les identités de volumes figées après confirmation. Les résultats du mode sûr n’affichent jamais ce bouton Corbeille. **Voir les éléments non nettoyés** regroupe les éléments conservés par motif, et l'historique conserve les 100 derniers nettoyages.

---

## Télécharger ou compiler depuis les sources

### Option 1 — Installateurs Windows (`Setup.exe`)

Téléchargez l'installateur adapté à votre appareil depuis la [dernière version stable](https://github.com/halerose/qingli/releases/latest). Vérifiez le fichier à l'aide du document `SHA256SUMS.txt` fourni. Consultez les [notes de version](./docs/releases/) pour connaître les changements de chaque version.

À partir de la v2.0.1, Purge vérifie et télécharge les mises à jour depuis le dépôt public `halerose/qingli` sans jeton GitHub. Par défaut, l'application vérifie la dernière version stable au démarrage. Vous choisissez quand télécharger et redémarrer pour l'installer. Si votre version actuelle demande un jeton GitHub, installez la dernière version manuellement pour bénéficier des mises à jour sans jeton.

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
| `--scheduled-clean` | Mode en arrière-plan du Planificateur de tâches Windows. Respecte les disques sélectionnés et les exclusions. Les cibles admissibles peuvent inclure les fichiers temporaires personnels (`%TEMP%`) et les caches globaux de développement. Les fichiers sont toujours uniquement déplacés vers la Corbeille ; la Corbeille n’est jamais vidée automatiquement. |
| `--selftest` | Exécute une passe de vérification automatique sur les scanners Caches d'apps, Outils de dev, Désinstalleur et Carte du disque, parcourt toutes les pages, alterne les thèmes clair et sombre, bascule entre l'anglais et le français, puis se ferme avec le code `0`. |

---

## Raccourcis clavier

| Raccourci | Action |
| :--- | :--- |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | Analyser la page active : Caches d'apps, Outils de dev, Fichiers volumineux et Désinstalleur relancent leur analyse ; Carte du disque actualise le dossier courant ; les autres pages lancent l'analyse complète. |
| <kbd>Ctrl</kbd>+<kbd>Maj</kbd>+<kbd>R</kbd> | Analyser toutes les catégories sur les disques actifs |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> à <kbd>Ctrl</kbd>+<kbd>5</kbd> | Basculer entre *Vue d'ensemble*, *Caches*, *Outils de dev*, *Fichiers volumineux* et *Désinstallateur* |

---

## Licence

Distribué sous [Licence MIT](./LICENSE).

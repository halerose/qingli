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

1. Choisissez un disque dans **Nettoyer**. La jauge indique l’espace utilisé et l’espace libre. En mode prudent par défaut, **Nettoyage sûr estimé** indique la taille totale des fichiers pouvant être nettoyés en toute sécurité. Les fichiers placés dans la Corbeille occupent toujours de l’espace.

2. Dans la barre latérale, sélectionnez **Carte du disque**. Sélectionnez la tuile d’un dossier pour voir ce qui occupe de l’espace à l’intérieur.

3. Si la tuile **Autres éléments** apparaît, sélectionnez-la pour voir les petits fichiers et dossiers regroupés. Survolez la tuile pour obtenir un aperçu.

---

## Qu'est-ce que Purge ?

**Purge** est un analyseur d'espace disque, nettoyeur de caches système et nettoyeur d'artefacts de développement natif **WinUI 3** pour **Windows 11 et Windows 10**. Il inspecte tous vos disques locaux et amovibles (`C:`, `D:`, `E:`, ou l'ensemble des disques combinés), résume dans la page **Nettoyer** l’espace récupérable (caches d’apps, outils de dev, fichiers volumineux, OneDrive, applications installées et restes) et propose une **Carte du disque** proportionnelle distincte pour parcourir la taille des dossiers sur les disques sélectionnés. L’optimisation, les applications au démarrage et la maintenance système ont été déplacées dans le menu **Plus** en bas de la barre latérale.

Chaque élément est documenté en langage clair pour expliquer son rôle et l'effet de son nettoyage. **Par défaut, les éléments nettoyés sont envoyés dans la Corbeille de Windows (mode prudent).** Un sélecteur segmenté en haut de la zone principale peut activer le **mode sûr** pour la session en cours uniquement : après une confirmation irréversible distincte, seuls les caches sûrs de la liste blanche positive compilée sont supprimés définitivement directement, sans passer par la Corbeille, et le mode prudent ne fait jamais appel à la suppression définitive. Dans les deux modes, les fichiers volumineux, le déplacement de fichiers OneDrive vers la Corbeille, le nettoyage des restes du désinstalleur, le nettoyage rapide de la notification, celui de l’accueil et le nettoyage planifié ne font que déplacer des fichiers vers la Corbeille, sans suppression définitive. Deux actions distinctes ne sont pas des déplacements vers la Corbeille : le désinstalleur lance le programme de désinstallation Windows enregistré par chaque application, et l’action OneDrive de libération de l’espace local passe les fichiers locaux sélectionnés en ligne uniquement sans les supprimer de OneDrive. Le déplacement ne libère pas immédiatement d'espace disque. Le vidage de la Corbeille est toujours une action manuelle distincte ; depuis un résultat du mode prudent, le rappel de restauration et **Vider la Corbeille pour libérer de l’espace** n’apparaissent que si ce résultat est un nettoyage vers la Corbeille (ni maintenance ni désinstallation mixte) ayant déplacé des éléments confirmés ou pouvant en avoir déplacé une partie, et le bouton exige en plus au moins un volume cible vérifié enregistré dans ce résultat ; il reste strictement lié aux racines de volumes enregistrées sur ce résultat. Les résultats et l’historique distinguent la taille logique estimée de la variation mesurée de l’espace libre sur les disques cibles (influencée par les écritures concurrentes, la compression et la libération différée).

---

## Pourquoi Purge est différent

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Architecture de sécurité de Purge en 3 étapes : Analyse multi-disques par périmètre, Liste blanche stricte, et modes prudent / sûr avec la Corbeille">
</p>

| Principe | Garantie technique |
| :--- | :--- |
| **Corbeille par défaut** | Utilise la Corbeille de Windows par défaut. L’ancienne option **Vider la Corbeille après nettoyage** est retirée ; le vidage de la Corbeille reste toujours une action manuelle distincte. Le nettoyage rapide de la zone de notification, celui de l’accueil et le nettoyage planifié déplacent uniquement des éléments vers la Corbeille et ne vident jamais la Corbeille. |
| **Mode sûr optionnel pour la session** | Le sélecteur de mode en haut active le mode sûr uniquement pour la session en cours. Seule la liste blanche positive compilée est supprimée définitivement, après une confirmation irréversible explicite qui annule par défaut ; les éléments autorisés et les éléments ignorés par la politique sont listés avant confirmation. Le mode prudent ne référence jamais le moteur de suppression définitive. Dans les deux modes, les fichiers volumineux, le déplacement de fichiers OneDrive vers la Corbeille, le nettoyage des restes du désinstalleur, le nettoyage rapide de la notification, celui de l’accueil et le nettoyage planifié ne font que déplacer des fichiers vers la Corbeille ; le lancement du programme de désinstallation Windows enregistré par l’application et l’action OneDrive de libération de l’espace local (fichiers locaux passés en ligne uniquement) ne sont pas des déplacements vers la Corbeille. |
| **Liste blanche stricte (Allowlist)** | Le nettoyage sûr en un clic ne prend que les entrées du catalogue marquées « Sûr à nettoyer » (jamais les caches GPU/DirectX réservés au nettoyage manuel) ainsi que les caches globaux de développement marqués sûrs. Vérifiez les autres éléments pris en charge avant de confirmer. Le catalogue cible les dossiers de cache. Purge bloque les dossiers de clés SSH/GPG et les coffres d’identifiants connus. |
| **Analyse & périmètre multi-disques** | Analysez tous les disques fixes et amovibles (**Tous les disques**) en une fois ou basculez vers un disque précis (`C:`, `D:`, `E:`) dans **Nettoyer** ou avec le sélecteur de disque des pages d’analyse comme **Carte du disque**. Ce choix s’applique aux résultats, au nettoyage et aux actions de Purge sur la Corbeille. |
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

### Navigation

La barre latérale conserve trois entrées permanentes : **Nettoyer**, **Carte du disque** et **Réglages**. Le menu **Plus** en bas regroupe **Optimisation & Démarrage**, **À propos** et **Gérer la Corbeille** (ouvrir la Corbeille dans Windows, restaurer des éléments…, ou vider le périmètre sélectionné après confirmation). Les Caches d’applications, Outils de dev, Fichiers volumineux, OneDrive et le Désinstalleur s’ouvrent depuis la page **Nettoyer** comme sous-pages avec une barre **Retour au nettoyage** et un fil d’Ariane. Le thème et la langue se règlent dans les réglages ; la barre latérale n’a pas de boutons rapides.

1. **Nettoyer et carte du disque** — **Nettoyer** résume l’occupation des disques et les estimations par catégorie ; la ligne OneDrive apparaît lorsqu’un dossier OneDrive est présent. **Carte du disque** présente les dossiers et fichiers analysés sur une carte en lecture seule, avec une recherche et un filtre par catégorie.
2. **Caches d'applications** — Caches de navigateurs (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), caches de shaders DirectX et de pilotes graphiques (nettoyage manuel uniquement), fichiers temporaires Windows, cache de téléchargement Windows Update, cache Internet, vidages de plantage et rapports d'erreur, ainsi que les caches de Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia et les programmes de mise à jour Electron en attente. Onglets de filtre : *Sûr à nettoyer*, *À vérifier* et *Nettoyage manuel*.
3. **Outils de développement** — Caches globaux d'outils (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor), artefacts de build tels que `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle` et `.pytest_cache`, émulateurs Android Studio AVD et dossiers de worktrees d'agents IA (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protégés lorsque Git les signale enregistrés, modifiés ou non vérifiables. L'ancienneté minimale des artefacts de projet se règle dans **Réglages → Ancienneté des artefacts de projets** (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*). Onglets de la page : *Caches globaux*, *Artefacts de build* et *Émulateurs et espaces IA*.
4. **Fichiers volumineux, modèles IA et doublons** — Analyse en arrière-plan des dossiers utilisateur courants et des dossiers à la racine des disques non système (`>= 5 Mo`, avec des seuils de taille jusqu'à `> 1 Go` et les filtres d'âge *Tout âge*, *> 30 jours*, *> 90 jours* et *> 1 an*). Filtres par catégorie, chacun affichant son nombre d’éléments : *Tout*, *Vidéos et enregistrements*, *Musique et enregistrements*, *Photos et images*, *Documents et PDF*, *Archives*, *Images système d'installation*, *Disques de machine virtuelle*, *Fichiers de modèles IA* (Ollama, Hugging Face Hub, LM Studio, GPT4All, Jan), *Doublons*, *Fichiers locaux OneDrive* et *Autres fichiers volumineux*. La détection des doublons se lance à la demande avec **Rechercher les doublons** dans la catégorie *Doublons* (jamais automatiquement pendant une analyse) : elle regroupe par taille, compare une empreinte partielle puis vérifie le SHA-256 complet ; **Garder un exemplaire de chaque** sélectionne les copies en trop, et les doublons sélectionnés sont revérifiés par rapport à l'exemplaire conservé avant déplacement.
5. **Désinstallateur, restes orphelins et outils CLI** — Inspecte les applications installées avec extraction de leurs icônes, vues Grille et Liste, tri par **Taille (décroissante)**, **Taille (croissante)** ou **Nom (A à Z)**, recherche et désinstallation simple ou par lots. Il repère les dossiers `%LOCALAPPDATA%` / `%APPDATA%` potentiellement orphelins, liste les outils installés par **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`) et **uv** (`%APPDATA%\uv\tools`), et affiche une feuille de révision avant de lancer les désinstalleurs enregistrés ou de déplacer les restes et outils sélectionnés vers la Corbeille.
6. **Optimisation : applications au démarrage et maintenance système** — La page **Optimisation** (dans le menu **Plus**) comporte deux onglets. *Applications au démarrage* regroupe les entrées par source — **Utilisateur actuel**, **Système / tous les utilisateurs** et **Store / applications empaquetées** — et indique sur le groupe système que des droits administrateur peuvent être requis. Elle inspecte les entrées de démarrage utilisateur et système, les raccourcis des dossiers de démarrage et les tâches des applications empaquetées ; les entrées prises en charge peuvent être activées ou désactivées sur place et Windows demande une autorisation administrateur pour les modifications système. L'analyse ignore les dossiers de démarrage sur un chemin UNC ou un lecteur réseau mappé ; les entrées du registre pointant vers le réseau restent visibles avec une icône générique et leurs cibles ne sont pas lues. *Maintenance système* propose des tâches sûres : **Vider le cache DNS Windows**, **Régénérer le cache de miniatures de l'Explorateur**, **Nettoyer le cache local du Microsoft Store** et **Purger les installeurs de mises à jour obsolètes**.
7. **OneDrive** — Apparaît comme une ligne sur la page **Nettoyer** lorsqu'un dossier OneDrive est détecté. Il liste les fichiers OneDrive d'au moins 1 Mo selon leur état *Sur ce PC*, *En ligne* ou *Épinglés*, affiche une barre de répartition local / épinglé / cloud, permet de passer des fichiers locaux en ligne uniquement (`attrib +U -P`) pour libérer de l'espace sans les supprimer de OneDrive, et peut déplacer les fichiers sélectionnés vers la Corbeille.

### Réglages et automatisation

- **Apparence & Langue** — Thème Système, Clair ou Sombre ; interface English, Français ou 简体中文, réglés depuis cette page (la barre latérale n’a plus de boutons rapides de thème ou de langue). L’effet de verre liquide s’applique à la barre latérale, au sélecteur de disque, aux onglets et aux interrupteurs. Les animations de sélection, d’appui et d’ouverture des menus suivent le réglage de Windows.
- **Automatisation & Projets** — Lancer au démarrage de Windows, Nettoyage automatique sécurisé (Désactivé, Chaque semaine, Chaque mois ou Chaque trimestre ; exécute `--scheduled-clean` via la tâche planifiée `PurgeSafeCleanup`), Ancienneté des artefacts de projets (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*), Vérifier les mises à jour au démarrage et Dossiers de projets personnalisés analysés par Outils de dev.
- **Corbeille** — Le nettoyage déplace les éléments vers la Corbeille par défaut (mode prudent). Le mode sûr s’active uniquement pour la session en cours et ne supprime définitivement que les caches sûrs de la liste blanche après une confirmation distincte ; le changement de mode est bloqué pendant une analyse ou un nettoyage et réinitialise les filtres et sélections. Le menu **Plus → Gérer la Corbeille** permet de l’ouvrir dans Windows, de restaurer des éléments ou de vider manuellement le périmètre sélectionné après confirmation. En mode sûr, la page Caches d’applications désactive l’onglet **À vérifier** ; les lignes hors liste blanche correspondant au filtre actif restent affichées dans la liste, ne peuvent pas être cochées et un message explique pourquoi. Outils de dev n’autorise que les caches globaux sûrs de la liste blanche ; les fichiers volumineux, OneDrive et le désinstalleur conservent leur comportement Corbeille, mise en ligne uniquement ou désinstalleur officiel. L’ancienne option **Vider la Corbeille après nettoyage** a été retirée ; après la mise à jour, la clé retirée présente dans les anciens fichiers de réglages est ignorée, tous les autres réglages restent inchangés, et elle ne déclenche jamais de vidage automatique ni de suppression définitive.
- **Historique des nettoyages** — Conserve les 100 derniers nettoyages avec la taille logique estimée et la variation mesurée de l’espace libre des disques cibles (si disponible), et permet de rouvrir le détail des éléments conservés, ignorés ou en échec (jusqu’à 50 entrées par liste de détails, par exemple les éléments déplacés, ignorés ou en échec).
- **Dossiers exclus & Maintenance** — Gérez les chemins exclus. **Désinstaller Purge...** supprime l’entrée de démarrage et la tâche planifiée, puis déplace les données locales de Purge vers la Corbeille. Utilisez la fonction de désinstallation de Windows pour supprimer l’application installée.

### Vérification et résultats du nettoyage

Pour un nettoyage manuel des fichiers temporaires personnels (`%TEMP%`), la confirmation vérifie les fichiers un par un. Elle indique la taille relevée, le nombre et la taille estimés des fichiers à déplacer vers la Corbeille et les éléments qui devraient rester. Le mode sûr affiche à la place une confirmation irréversible distincte qui annule par défaut, avertit en ambre (jamais en vert) et liste les cibles autorisées ainsi que les éléments ignorés par la politique. Le panneau de progression affiche la phase en cours et le nombre d'éléments traités, en distinguant le déplacement vers la Corbeille de la suppression définitive. Le résultat distingue les éléments déplacés ou supprimés définitivement, ignorés et en échec, ainsi que la taille logique estimée ou supprimée et la variation mesurée de l’espace libre sur les disques cibles (influencée par les écritures concurrentes, la compression et la libération différée). En mode prudent, un résultat de nettoyage vers la Corbeille (ni maintenance ni désinstallation mixte) affiche un rappel honnête de restauration et **Vider la Corbeille pour libérer de l’espace** lorsque le résultat a confirmé le déplacement d’au moins un élément ou peut en avoir partiellement déplacé ; le bouton exige aussi au moins un volume cible vérifié enregistré dans ce résultat. Il actualise les disques et revérifie les identités de volumes figées avant de vider après une confirmation qui annule par défaut, et ne retombe jamais sur tous les disques. Les résultats du mode sûr n’affichent jamais ce bouton Corbeille. **Voir les éléments non nettoyés** regroupe les éléments conservés par motif, et l'historique conserve les 100 derniers nettoyages.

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

### Canal bêta (préversion)

Purge dispose de deux canaux de publication. `main` est le canal stable et les mises à jour intégrées ne vérifient que la dernière version stable publiée sur GitHub. `beta` est le canal de test : les modifications fusionnées dans `beta` sont compilées et publiées automatiquement sur la [préversion Beta](https://github.com/halerose/qingli/releases/tag/beta) fixe ; les mises à jour bêta se téléchargent et s’installent manuellement depuis cette page.

Les deux canaux correspondent à la même application et remplacent l’installation existante ; utilisez la même architecture et le même mode d’installation. Les versions bêta sont produites par un workflow automatique et ne passent pas par le processus de publication signée des versions stables. Le nom des installateurs bêta contient `beta` et leur version produit inclut un numéro de build et le hash court du commit ; l’affichage et la comparaison des mises à jour utilisent toujours la version numérique de base, donc une version stable identique ne remplacera pas automatiquement une version bêta. Pour revenir à la version stable, téléchargez et installez manuellement l’installateur stable de la même architecture. Les versions bêta affichent un badge BETA au-dessus du titre en haut à gauche ; les versions stables le masquent.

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
| `--recover` | Ouvre la fenêtre de récupération native (identique au raccourci **Réparer Purge** du menu Démarrer). |

---

## Récupération au démarrage

À chaque tentative de démarrage, Purge ne conserve que les tentatives de démarrage non stabilisées enregistrées au cours des 60 dernières secondes ; si deux de ces tentatives sont déjà enregistrées, cette troisième tentative de démarrage ouvre automatiquement la fenêtre de récupération native (les tentatives antérieures de plus de 60 secondes sont écartées et ne comptent pas dans le seuil) ; vous pouvez aussi l’ouvrir depuis le raccourci **Réparer Purge** du menu Démarrer. Un démarrage est considéré comme stable une fois la fenêtre principale restée ouverte 10 secondes ; un démarrage stable ou une fermeture normale de la fenêtre principale efface le compteur de tentatives enregistré. Depuis la fenêtre de récupération, vous pouvez :

- réinitialiser les paramètres — Purge sauvegarde `settings.json` et démarre en mode de récupération au démarrage (`--safe-mode`) sans visite d’accueil, analyse automatique ni vérification des mises à jour au démarrage ; l’historique des nettoyages est conservé ;
- réinstaller la version précédente fonctionnelle — lorsqu’un installateur précédent vérifié est en cache hors ligne ; sinon Purge propose d’ouvrir la page de téléchargement de la dernière version stable ;
- ouvrir la page de téléchargement de la dernière version stable.

Le mode de récupération au démarrage (`--safe-mode`) ne fait qu’ignorer la visite d’accueil, l’analyse automatique et la vérification des mises à jour au démarrage ; il est distinct du sélecteur **Mode sûr** (niveau de nettoyage) en haut de la fenêtre principale et ne change pas le niveau de nettoyage. Les mises à jour automatiques essaient de conserver le dernier installateur vérifié pour le repli hors ligne et revérifient son SHA-256 avant de le lancer.

---

## Raccourcis clavier

| Raccourci | Action |
| :--- | :--- |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | Analyser la page active : Caches d'apps, Outils de dev, Fichiers volumineux et Désinstalleur relancent leur analyse ; Carte du disque actualise le dossier courant ; les autres pages lancent l'analyse complète. |
| <kbd>Ctrl</kbd>+<kbd>Maj</kbd>+<kbd>R</kbd> | Analyser toutes les catégories sur les disques actifs |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> à <kbd>Ctrl</kbd>+<kbd>5</kbd> | Basculer entre *Nettoyer*, *Caches d'apps*, *Outils de dev*, *Fichiers volumineux* et *Désinstalleur* |

---

## Licence

Distribué sous [Licence MIT](./LICENSE).

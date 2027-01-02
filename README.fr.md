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

1. Choisissez un disque dans **Nettoyer**. La jauge indique l’espace utilisé et l’espace libre. En mode prudent par défaut, **Prêt à nettoyer** indique la taille estimée des fichiers pouvant être nettoyés en toute sécurité. Les fichiers placés dans la Corbeille occupent toujours de l’espace.

2. Dans la barre latérale, sélectionnez **Carte du disque**. Sélectionnez la tuile d’un dossier pour voir ce qui occupe de l’espace à l’intérieur.

3. Si la tuile **Autres éléments** apparaît, sélectionnez-la pour voir les petits fichiers et dossiers regroupés. Survolez la tuile pour obtenir un aperçu.

---

## Qu'est-ce que Purge ?

**Purge** est un analyseur d'espace disque, nettoyeur de caches système et nettoyeur d'artefacts de développement natif **WinUI 3** pour **Windows 11 et Windows 10**. Il inspecte les disques locaux et amovibles (`C:`, `D:`, `E:`, ou tous combinés), résume dans **Nettoyer** l’espace récupérable (caches d’apps, outils de dev, fichiers volumineux, OneDrive, applications installées et restes) et propose une **Carte du disque** en lecture seule pour parcourir la taille des dossiers. L’optimisation, les applications au démarrage et la maintenance système se trouvent dans **Optimisation & Démarrage** de la barre latérale. Chaque élément explique ce qu’il est et l’effet de son nettoyage.

Par défaut, les éléments nettoyés vont dans la Corbeille de Windows (mode prudent). Le sélecteur de mode de nettoyage (en-tête de page ou carte de nettoyage de l’accueil, ou liste **Mode de suppression** dans les sous-pages de nettoyage) active le **mode sûr** pour la session en cours uniquement : après une confirmation irréversible distincte qui annule par défaut, seule la liste blanche positive compilée des caches sûrs est supprimée définitivement, sans passer par la Corbeille ; le mode prudent ne fait jamais appel à la suppression définitive. Dans les deux modes, les fichiers volumineux, le déplacement de fichiers OneDrive vers la Corbeille, le nettoyage des restes du désinstalleur, le nettoyage rapide de la notification, celui de l’accueil et le nettoyage planifié ne font que déplacer vers la Corbeille. Ne sont pas des déplacements vers la Corbeille : le lancement par le désinstalleur du programme Windows enregistré par chaque application, et l’action OneDrive de libération de l’espace local qui passe les fichiers locaux sélectionnés en ligne uniquement sans les supprimer de OneDrive. Le déplacement ne libère pas immédiatement d’espace ; le vidage de la Corbeille reste toujours une action manuelle distincte. Un résultat de nettoyage vers la Corbeille en mode prudent (ni maintenance ni désinstallation mixte) affiche son rappel de restauration s’il a confirmé avoir déplacé au moins un élément ou pu en déplacer partiellement ; le bouton **Vider la Corbeille pour libérer de l’espace** n’est affiché que si le résultat a en outre enregistré au moins une racine de volume cible disponible et vérifiée (sans racine vérifiée, seul le rappel de restauration est affiché et le bouton reste masqué) et reste lié à ces racines de volumes enregistrées. Les résultats et l’historique distinguent la taille logique estimée de la variation mesurée de l’espace libre sur les disques cibles (écritures concurrentes, compression et libération différée). Règles complètes : [docs/DISKS-AND-RECYCLE-BIN.md](./docs/DISKS-AND-RECYCLE-BIN.md).

---

## Pourquoi Purge est différent

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Architecture de sécurité de Purge en 3 étapes : Analyse multi-disques par périmètre, Liste blanche stricte, et modes prudent / sûr avec la Corbeille">
</p>

| Principe | Garantie technique |
| :--- | :--- |
| **Corbeille par défaut** | Utilise la Corbeille de Windows par défaut. L’ancienne option **Vider la Corbeille après nettoyage** est retirée ; le vidage de la Corbeille reste une action manuelle distincte. Le nettoyage rapide de la notification, celui de l’accueil et le nettoyage planifié ne suppriment jamais définitivement et ne vident jamais la Corbeille. |
| **Mode sûr optionnel pour la session** | Le sélecteur de mode de nettoyage (ou la liste **Mode de suppression** des sous-pages de nettoyage) active le mode sûr uniquement pour la session en cours ; seule la liste blanche positive compilée est supprimée définitivement, après une confirmation irréversible explicite qui annule par défaut et liste les éléments autorisés et ceux ignorés par la politique. Le mode prudent ne référence jamais le moteur de suppression définitive. Fichiers volumineux, déplacement OneDrive vers la Corbeille, restes du désinstalleur, nettoyage rapide de la notification, de l’accueil et nettoyage planifié restent limités à la Corbeille. |
| **Liste blanche stricte (Allowlist)** | Le nettoyage sûr en un clic ne prend que les entrées du catalogue marquées « Sûr à nettoyer » (jamais les caches GPU/DirectX réservés au nettoyage manuel) et les caches globaux de développement sûrs. Vérifiez les autres éléments pris en charge avant de confirmer. Le catalogue cible les dossiers de cache ; Purge bloque les dossiers de clés SSH/GPG et les coffres d’identifiants connus. |
| **Analyse & périmètre multi-disques** | Analysez tous les disques fixes et amovibles (**Tous les disques**) ou basculez vers un disque précis (`C:`, `D:`, `E:`) dans **Nettoyer** ou avec le sélecteur de disque des pages d’analyse comme **Carte du disque**. Ce choix s’applique aux résultats, au nettoyage et aux actions de Purge sur la Corbeille. |
| **Conçu pour les développeurs** | Détecte les caches globaux (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `Composer`, `Playwright`, `JetBrains`, `VS Code`, `Cursor`) et les artefacts de build (`node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`/`venv`, `.gradle`, `.pytest_cache`), plus les AVD Android et worktrees d’agents IA. Les worktrees Git enregistrés, modifiés ou non vérifiables sont protégés. |
| **Désinstallateur avec icônes natives** | Extraction d’icônes depuis le Registre Windows, le dossier d’installation et les raccourcis du menu Démarrer, avec un catalogue d’icônes de marque de secours. Vue grille ou liste, recherche, tri par **Taille (décroissante)**, **Taille (croissante)** ou **Nom (A à Z)**. Une feuille de révision précède la désinstallation simple ou par lots et peut nettoyer en option les données résiduelles éligibles en correspondance exacte. |
| **Exécution en arrière-plan (Zone de notification)** | La fermeture de la fenêtre laisse Purge actif dans la zone de notification Windows (`Shell_NotifyIconW`), avec accès rapide aux analyses, au nettoyage sûr, à la Corbeille et aux principales pages. Le nettoyage rapide sûr ne déplace que vers la Corbeille ; sans résultat d’analyse valide, il ouvre la fenêtre principale et lance une analyse au lieu de nettoyer. Choisissez **Quitter Purge** dans le menu de la zone de notification pour quitter. |
| **Respect de OneDrive & des liens NTFS** | Ne traverse jamais les jonctions ou liens symboliques NTFS et libère l’espace local des fichiers OneDrive (`attrib +U -P`) tout en les conservant dans le cloud. |
| **Confidentialité et langues** | Nettoyage local, sans télémétrie. Purge utilise GitHub pour vérifier et télécharger les mises à jour. Choix **Français / English / 简体中文** dans les réglages et thèmes **Système / Clair / Sombre**. |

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

Index module → fichiers de code : [docs/CODE-MAP.md](./docs/CODE-MAP.md).

### Navigation

La barre latérale comporte deux sections directes : au-dessus du séparateur **Nettoyer**, **Carte du disque** et **Optimisation & Démarrage** ; en dessous **Corbeille**, **Réglages** et **À propos**. **Corbeille** ouvre directement un menu à plat (ouvrir la Corbeille dans Windows, restaurer des éléments…, puis l’action destructive Vider la Corbeille… en dernier), et le badge de mise à jour se trouve sur **À propos**. Les Caches d’applications, Outils de dev, Fichiers volumineux, OneDrive et le Désinstalleur s’ouvrent depuis **Nettoyer** comme sous-pages avec un bouton **Retour au nettoyage**, un titre et un résumé, et leurs propres commandes d’analyse et de **Mode de suppression**. Le thème et la langue se règlent dans les réglages ; la barre latérale n’a pas de boutons rapides.

1. **Nettoyer et carte du disque** — **Nettoyer** résume l’occupation des disques et affiche par catégorie les montants **Nettoyable** et **Total** ; la ligne OneDrive apparaît lorsqu’un dossier OneDrive est présent. **Carte du disque** présente les dossiers et fichiers analysés sur une carte en lecture seule, avec recherche et filtre par catégorie.
2. **Caches d'applications** — Caches de navigateurs (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), caches de shaders DirectX/GPU (nettoyage manuel uniquement), Temp Windows, téléchargements Windows Update, cache Internet, vidages de plantage et rapports d'erreur, plus Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia et programmes de mise à jour Electron en attente. Onglets : *Sûr à nettoyer*, *À vérifier*, *Nettoyage manuel*.
3. **Outils de développement** — Caches globaux d'outils (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor) ; artefacts de build tels que `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`/`venv`, `.gradle` et `.pytest_cache` ; émulateurs Android Studio AVD ; dossiers de worktrees d'agents IA (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protégés lorsque Git les signale enregistrés, modifiés ou non vérifiables. Ancienneté des artefacts : **Réglages → Artefacts de projets modifiés depuis** (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*). Onglets : *Caches globaux*, *Artefacts de build*, *Émulateurs et espaces IA*.
4. **Fichiers volumineux, modèles IA et doublons** — Analyse en arrière-plan des dossiers utilisateur courants et des dossiers racine des disques non système (`>= 5 Mo`, seuils `> 5 Mo`, `> 50 Mo`, `> 250 Mo`, `> 1 Go` ; âge *Tout âge*, *> 30 jours*, *> 90 jours*, *> 1 an*). Filtres avec compteurs : *Tout*, *Vidéos et enregistrements*, *Musique et enregistrements*, *Photos et images*, *Documents et PDF*, *Archives*, *Images système d'installation*, *Disques de machine virtuelle*, *Fichiers de modèles IA* (Ollama, Hugging Face Hub, LM Studio, GPT4All, Jan), *Doublons*, *Fichiers locaux OneDrive*, *Autres fichiers volumineux*. Sur les fenêtres étroites, les filtres supplémentaires passent dans le menu **Plus**. La détection des doublons se lance à la demande avec **Rechercher les doublons** dans la catégorie *Doublons* (jamais automatiquement pendant une analyse) : elle regroupe par taille, compare une empreinte partielle puis vérifie le SHA-256 complet ; **Garder un exemplaire de chaque** sélectionne les copies en trop et conserve l’exemplaire de référence, et les doublons sélectionnés sont revérifiés par rapport à lui avant déplacement.
5. **Désinstalleur, restes orphelins et outils CLI** — Applications installées avec extraction d’icônes, vues Grille/Liste, tri par **Taille (décroissante)**, **Taille (croissante)** ou **Nom (A à Z)**, recherche, désinstallation simple ou par lots (feuille de révision avec nettoyage optionnel des restes éligibles en correspondance exacte). Détecte les dossiers `%LOCALAPPDATA%` / `%APPDATA%` potentiellement orphelins ; liste les outils **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`) et **uv** (`%APPDATA%\uv\tools`) ; une boîte de confirmation précède le déplacement des restes et outils sélectionnés vers la Corbeille.
6. **Optimisation : applications au démarrage et maintenance système** — Dans la page **Optimisation & Démarrage** de la barre latérale, deux onglets. *Applications au démarrage* regroupe par source — **Utilisateur actuel**, **Système / tous les utilisateurs**, **Store / applications empaquetées** — en signalant que des droits administrateur peuvent être requis sur le groupe système. Elle inspecte entrées utilisateur/système, raccourcis des dossiers de démarrage et tâches des applications empaquetées ; les entrées prises en charge se basculent sur place et Windows demande une autorisation administrateur pour les modifications système. L’analyse ignore les dossiers de démarrage sur chemin UNC ou lecteur réseau mappé ; les entrées du registre pointant vers le réseau restent visibles avec une icône générique et ne sont pas lues. *Maintenance système* : **Vider le cache DNS Windows**, **Régénérer le cache de miniatures de l'Explorateur**, **Nettoyer le cache local du Microsoft Store**, **Purger les installeurs de mises à jour obsolètes**.
7. **OneDrive** — Une ligne sur **Nettoyer** lorsqu’un dossier OneDrive est présent. Liste les fichiers OneDrive d’au moins 1 Mo comme *Sur ce PC*, *En ligne* ou *Épinglés*, affiche une barre local / épinglé / cloud, passe les fichiers locaux sélectionnés en ligne uniquement (`attrib +U -P`) sans les supprimer de OneDrive, et peut déplacer les fichiers sélectionnés vers la Corbeille.

### Réglages et automatisation

- **Apparence & Langue** — Système, Clair ou Sombre ; English, Français ou 简体中文 — tout depuis cette page (pas de boutons rapides dans la barre latérale). Barre latérale, sélecteur de disque, onglets et interrupteurs en verre liquide ; animations de sélection, d’appui et de menu selon le réglage Windows.
- **Automatisation & Projets** — Lancer au démarrage de Windows ; Nettoyage automatique sécurisé (Désactivé, Chaque semaine, Chaque mois, Chaque trimestre ; exécute `--scheduled-clean` via la tâche `PurgeSafeCleanup`) ; Artefacts de projets modifiés depuis (*Tous les projets*, *> 30 jours*, *> 90 jours*, *> 180 jours*) ; Vérifier les mises à jour au démarrage ; Dossiers de projets personnalisés analysés par Outils de dev.
- **Corbeille** — Le nettoyage va par défaut dans la Corbeille (mode prudent). Le mode sûr, limité à la session, ne supprime définitivement que les caches sûrs de la liste blanche après une confirmation distincte ; le changement de mode est bloqué pendant une analyse ou un nettoyage et réinitialise filtres et sélections. L’entrée **Corbeille** de la barre latérale ouvre, restaure ou vide le périmètre sélectionné après confirmation. Chaque sous-page de nettoyage reflète le mode de la session via sa liste **Mode de suppression**. En mode sûr, l’onglet **À vérifier** de Caches d’applications est désactivé, et les lignes hors liste blanche correspondant au filtre actif restent affichées sans pouvoir être cochées avec un message expliquant pourquoi ; Outils de dev n’autorise que les caches globaux sûrs de la liste blanche ; fichiers volumineux, OneDrive et désinstalleur conservent leur comportement Corbeille, en ligne uniquement ou désinstalleur officiel. L’ancienne clé **Vider la Corbeille après nettoyage** dans les anciens réglages est ignorée, ne déclenche jamais de vidage ni de suppression définitive, et laisse les autres réglages inchangés. Voir [docs/DISKS-AND-RECYCLE-BIN.md](./docs/DISKS-AND-RECYCLE-BIN.md).
- **Historique des nettoyages** — Conserve les 100 derniers nettoyages avec la taille logique estimée et la variation mesurée de l’espace libre cible (si disponible), et rouvre le détail des éléments conservés, ignorés ou en échec (jusqu’à 50 entrées par liste).
- **Dossiers exclus & Maintenance** — Gérez les chemins exclus. **Désinstaller Purge...** supprime l’entrée de démarrage et la tâche planifiée et déplace les données locales vers la Corbeille ; supprimez l’application installée avec le désinstalleur Windows.

### Vérification et résultats du nettoyage

Pour le nettoyage manuel des fichiers temporaires personnels (`%TEMP%`), la confirmation vérifie les fichiers un par un : taille relevée, nombre et taille estimés à déplacer vers la Corbeille, et éléments qui devraient rester. Le mode sûr affiche à la place une confirmation irréversible distincte qui annule par défaut, en ambre (jamais en vert), listant les cibles autorisées et les éléments ignorés par la politique. Le panneau de progression affiche la phase et le nombre d’éléments traités, en distinguant déplacement vers la Corbeille et suppression définitive. Le résultat sépare éléments déplacés ou supprimés définitivement, ignorés et en échec, plus la taille logique estimée/supprimée et la variation mesurée de l’espace libre cible (écritures concurrentes, compression et libération différée). En mode prudent, un résultat de nettoyage vers la Corbeille (ni maintenance ni désinstallation mixte) affiche le rappel de restauration s’il a confirmé avoir déplacé au moins un élément ou pu en déplacer partiellement, et n’affiche **Vider la Corbeille pour libérer de l’espace** que si le résultat a en outre enregistré au moins une racine de volume cible disponible et vérifiée (sans racine vérifiée, seul le rappel de restauration est affiché et le bouton reste masqué) ; le bouton actualise les disques, revérifie les identités de volumes figées après une confirmation qui annule par défaut, et ne retombe jamais sur tous les disques. Les résultats du mode sûr n’affichent jamais ce bouton. **Voir les éléments non nettoyés** regroupe les éléments conservés par motif ; l’historique conserve les 100 derniers nettoyages.

---

## Télécharger ou compiler depuis les sources

### Option 1 — Installateurs Windows (`Setup.exe`)

Téléchargez l'installateur adapté depuis la [dernière version stable](https://github.com/halerose/qingli/releases/latest) et vérifiez-le avec le `SHA256SUMS.txt` fourni. Les changements par version sont dans les [notes de version](./docs/releases/).

À partir de la v2.0.1, Purge vérifie et télécharge les mises à jour depuis le dépôt public `halerose/qingli` sans jeton GitHub. Par défaut, Purge vérifie la dernière version stable au démarrage ; vous choisissez quand télécharger et redémarrer. Si votre version actuelle demande un jeton GitHub, installez la dernière version manuellement une fois.

| Architecture | Nom de l'installateur | Systèmes cibles |
| :--- | :--- | :--- |
| **x64 (64 bits)** | `Purge-<version>-win-x64-Setup.exe` | PC Windows 10/11 Intel et AMD 64 bits |
| **ARM64** | `Purge-<version>-win-arm64-Setup.exe` | Snapdragon X Elite / Plus, Surface Pro, Windows on ARM |
| **x86 (32 bits)** | `Purge-<version>-win-x86-Setup.exe` | Systèmes et machines virtuelles Windows 32 bits |

Pour mettre à jour, faites un clic droit sur l'icône Purge dans la zone de notification, choisissez **Quitter Purge**, puis lancez l'installateur avec la même architecture et le même mode d'installation (utilisateur actuel ou tous les utilisateurs). L'installateur réutilise le dossier existant ; les réglages et l'historique restent dans `%LOCALAPPDATA%\Purge`.

### Canal bêta (préversion)

`main` est le canal stable ; les mises à jour intégrées ne vérifient que la dernière version stable GitHub. `beta` est le canal de test : les modifications fusionnées dans `beta` sont compilées et publiées automatiquement sur la [préversion Beta](https://github.com/halerose/qingli/releases/tag/beta) fixe, où les mises à jour bêta se téléchargent et s’installent manuellement.

Les deux canaux sont la même application et remplacent l’installation ; utilisez la même architecture et le même mode d’installation. Les versions bêta ne passent pas par le processus de publication signée stable ; leur nom contient `beta` et leur version produit ajoute un numéro de build et le hash court du commit, tandis que l’affichage et la comparaison des mises à jour utilisent toujours la version numérique de base : une version stable identique ne remplacera donc pas automatiquement une bêta. Pour revenir au stable, installez manuellement l’installateur stable de la même architecture. Les versions bêta affichent un badge BETA au-dessus du titre en haut à gauche ; les stables le masquent. Processus de publication : [docs/UPDATES.md](./docs/UPDATES.md).

### Option 2 — Compiler depuis les sources

- **Système d’exploitation** : Windows 10 (build 19041+) ou Windows 11 ; **cibles de compilation** prises en charge : **x64**, **ARM64**, **x86**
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
| `--scheduled-clean` | Mode en arrière-plan enregistré par le Planificateur de tâches Windows (`PurgeSafeCleanup`). Respecte les disques sélectionnés et les exclusions ; les cibles admissibles peuvent inclure les fichiers temporaires personnels (`%TEMP%`) et les caches globaux de développement. Les fichiers vont toujours uniquement vers la Corbeille ; la Corbeille n’est jamais vidée automatiquement. |
| `--selftest` | Exécute une passe de vérification automatique sur les scanners Caches d'apps, Outils de dev, Désinstalleur et Carte du disque, parcourt toutes les pages, alterne les thèmes clair et sombre, bascule entre l'anglais et le français, puis se ferme avec le code `0`. |
| `--recover` | Ouvre la fenêtre de récupération native (identique au raccourci **Réparer Purge** du menu Démarrer). |

---

## Récupération au démarrage

À chaque tentative de démarrage, Purge ne conserve que les tentatives non stabilisées enregistrées au cours des 60 dernières secondes ; si deux telles tentatives sont déjà enregistrées, cette troisième tentative ouvre automatiquement la fenêtre de récupération native (les tentatives de plus de 60 secondes sont écartées et ne comptent pas). Vous pouvez aussi l’ouvrir depuis le raccourci **Réparer Purge** du menu Démarrer. Un démarrage est stable une fois la fenêtre principale restée ouverte 10 secondes ; un démarrage stable ou une fermeture normale de la fenêtre principale efface le compteur. Depuis la fenêtre de récupération, vous pouvez :

- réinitialiser les paramètres — Purge sauvegarde `settings.json` et démarre en mode de récupération au démarrage (`--safe-mode`) sans visite d’accueil, analyse automatique ni vérification des mises à jour au démarrage ; l’historique des nettoyages est conservé ;
- réinstaller la version précédente fonctionnelle — lorsqu’un installateur précédent vérifié est en cache hors ligne ; sinon Purge propose d’ouvrir la page de téléchargement de la dernière version stable ;
- ouvrir la page de téléchargement de la dernière version stable.

Le mode de récupération au démarrage (`--safe-mode`) ne fait qu’ignorer la visite d’accueil, l’analyse automatique et la vérification des mises à jour au démarrage ; il est distinct du sélecteur de mode de nettoyage (**Corbeille** / **Suppression définitive (cette session)**) et ne change pas le mode de nettoyage. Les mises à jour automatiques essaient de conserver le dernier installateur vérifié pour le repli hors ligne et revérifient son SHA-256 avant de le lancer.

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

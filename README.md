# Moodle Bridge

**Tes cours Moodle dans un dossier de ton ordinateur, à jour tout seul.**

**Sur Mac et sur Windows** :
- [télécharger pour macOS](../../releases/latest/download/Moodle-Bridge-macOS.zip) ([comment l'installer](#sur-mac--télécharge-lapplication))
- [télécharger pour Windows](../../releases/latest/download/Moodle-Bridge-Windows.exe) ([comment l'installer](#sur-windows--télécharge-lapplication))

Moodle Bridge se connecte à ton Moodle comme le fait l'appli mobile officielle et récupère automatiquement :
- les **documents** des cours (PDF, diaporamas, sujets, archives…), rangés dans un dossier par cours ;
- les **devoirs et échéances** ;
- les **annonces**, avec un résumé si une IA est branchée ;
- les **textes** de Moodle : consignes, pages, présentations des sections, modalités de contrôle.

Il tient à jour un **coffre Obsidian** bien rangé : une page d'accueil, une note par matière, une note par devoir, les annonces, les modalités de contrôle et tes notes en tableaux, avec un lien vers chaque fichier. Ces notes sont générées sans IA, à chaque passage.

- **Lecture seule** : rien n'est jamais déposé, posté ni marqué comme lu sur Moodle.
- **Rien n'est écrasé** : tes annotations dans un PDF restent intactes. Une nouvelle version arrive à côté de l'ancienne.
- **Python seul**, sans paquet à installer. macOS et Windows, et en théorie Linux ([jamais testé](#sans-lapplication--dans-un-terminal)).
- **La plupart des Moodle conviennent** : le tien doit seulement autoriser l'appli mobile. L'installation le vérifie.

<table align="center">
  <tr>
    <th width="50%">macOS</th>
    <th width="50%">Windows</th>
  </tr>
  <tr>
    <td align="center">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/img/demo-sombre.gif">
        <img src="docs/img/demo-clair.gif" alt="Panneau de l'application sur Mac : nouveau cours, synchronisation, échéances, résumé d'une annonce, note mystère découverte, choix de l'IA">
      </picture>
    </td>
    <td align="center">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/img/windows-essentiel-sombre.png">
        <img src="docs/img/windows-essentiel-clair.png" alt="Le même panneau sur Windows, onglet Essentiel">
      </picture>
    </td>
  </tr>
</table>

<p align="center">
  <em>La même application, dans la <a href="docs/application-macos.md">barre des menus de macOS</a> et dans la <a href="docs/application-windows.md">zone de notification de Windows</a>. Les données sont fictives.</em>
</p>

## Nouveau dans la version 1.4

- **Tes documents d'un côté, ton code de l'autre**, si tu veux : les sujets restent dans ton coffre Obsidian, les données et les scripts vont dans un dossier jumeau, à ouvrir dans ton éditeur de code. Voir [Documents et code séparés](docs/configuration.md#documents-et-code-séparés).

## Nouveau dans la version 1.3

- **Une application pour Windows**, avec la même fenêtre d'installation et les mêmes onglets que sur Mac.
- **Ton établissement se cherche par son nom**, sa ville ou son sigle : plus besoin de connaître l'adresse de ton Moodle.
- **Les nouveaux cours s'ajoutent tout seuls**, ou attendent ta réponse dans l'onglet Essentiel : à toi de choisir.
- **Des IA qui tournent sur ton ordinateur** : Ollama, LM Studio et Strata, avec le modèle et le raisonnement de ton choix. L'application sait aussi installer une IA et t'y connecter.
- **Un même dossier pour plusieurs ordinateurs**, dans OneDrive ou iCloud : le deuxième reprend les cours, les règles et les documents du premier.
- **Sur Mac**, un clic droit sur l'icône pour synchroniser, et la synchronisation automatique ne s'arrête plus quand OneDrive ou iCloud ne garde un fichier qu'en ligne.

## Sur Mac : télécharge l'application

Pas de terminal, pas de `git` : l'application s'installe comme n'importe quelle autre, puis une fenêtre te guide pas à pas.

**[Télécharger Moodle Bridge pour macOS](../../releases/latest/download/Moodle-Bridge-macOS.zip)** (macOS 13 ou plus récent, Apple Silicon ou Intel)

1. Ouvre le zip et glisse **Moodle Bridge** dans le dossier **Applications**.
2. Ouvre-la. La première fois, macOS refuse : l'application n'est pas signée par un compte développeur Apple (payant). Va dans **Réglages Système › Confidentialité et sécurité**, puis clique sur **Ouvrir quand même** en bas de la page.
3. Suis la fenêtre : ton établissement, à chercher par son nom, puis le dossier des cours, une IA si tu veux, [la connexion](#première-connexion-à-moodle) et les cours à suivre. C'est tout : une petite toque apparaît dans la barre des menus, en haut à droite de l'écran.

Il faut Python 3.9 ou plus récent ; s'il manque, la fenêtre propose d'installer les outils d'Apple, qui le fournissent.

Pour mettre à jour, remplace l'application par la nouvelle version : tes réglages et tes cours sont conservés. Détails : [docs/application-macos.md](docs/application-macos.md).

## Sur Windows : télécharge l'application

La même application, dans la zone de notification : une petite toque en bas à droite de l'écran, derrière la flèche **^**.

**[Télécharger Moodle Bridge pour Windows](../../releases/latest/download/Moodle-Bridge-Windows.exe)** (Windows 10 ou 11)

1. Ouvre le fichier téléchargé. Windows affiche « Windows a protégé votre ordinateur », parce que l'application n'est pas signée : clique sur **Informations complémentaires**, puis sur **Exécuter quand même**.
2. Suis la fenêtre, comme sur Mac.

Il faut Python 3.9 ou plus récent ; s'il manque, la fenêtre propose de le télécharger depuis python.org (celui du Microsoft Store ne convient pas).

Pour garder l'icône toujours visible, fais-la glisser de la flèche **^** vers la barre des tâches. Pour mettre à jour, ouvre le nouveau fichier téléchargé. Détails : [docs/application-windows.md](docs/application-windows.md).

## Première connexion à Moodle

La fenêtre d'installation s'en occupe, sans terminal. Elle choisit la méthode d'après ton Moodle :
- **tu passes par une page de ton établissement** (CAS, ENT, Shibboleth, compte Microsoft…) : clique sur « Se connecter dans le navigateur », connecte-toi comme d'habitude, puis accepte quand le navigateur demande s'il peut ouvrir Moodle Bridge. La fenêtre se met à jour toute seule ;
- **tu as un identifiant et un mot de passe propres à Moodle** : tape-les dans la fenêtre.

Moodle Bridge ne garde **jamais ton mot de passe**. Il obtient de Moodle un *jeton*, la même clé que celle de l'appli mobile, et le range dans le coffre-fort de ton système : le Trousseau sur Mac, le Gestionnaire d'identification sur Windows. Quand le jeton expire, l'application affiche « Renouveler le jeton… » : un clic rouvre cette étape.

Rien ne revient du navigateur, ou tu préfères coller une clé de sécurité ? Voir [docs/premiere-connexion.md](docs/premiere-connexion.md#depuis-lapplication-macos-windows).

## Ou confie l'installation à ton agent IA

Tu ne veux vraiment rien comprendre, juste que ça marche, et vite ? Soit, on ne juge pas. Enfin, un peu. Clone le dépôt et ouvre-le avec Claude Code, Codex ou Gemini CLI :

```bash
git clone https://github.com/ArthurArctique/Moodle-Bridge.git
cd Moodle-Bridge
claude      # ou codex, ou gemini
```

Puis demande-lui : *« Installe Moodle Bridge pour moi. »*

L'agent trouve ses consignes dans le dépôt ([`AGENTS.md`](AGENTS.md)). Il te pose quelques questions : ton Moodle, où ranger tes cours, avec ou sans IA. Ensuite il installe tout. Une seule étape te revient : la connexion à Moodle, dans ton propre terminal, pour que ton mot de passe ne passe jamais par l'agent. Si tu passes par une page de ton établissement, elle est [un peu plus longue qu'avec l'application](#se-connecter-depuis-le-terminal).

Pendant qu'il travaille, tu pourrais lire la suite de ce README. Quelqu'un a passé des soirées à l'écrire, pour toi. Mais fais comme tu veux.

## Sans l'application : dans un terminal

Pour Linux, ou si tu préfères la ligne de commande sur Mac ou Windows. Avec l'application, tu peux sauter cette partie.

> [!WARNING]
> **Linux n'a jamais été testé.** Tout ce qui le concerne (installation, coffre du système, tâche planifiée, notifications) a été écrit par une IA et n'a jamais été lancé. Ça marchera peut-être, ou pas. Si tu essaies, raconte-moi dans une *issue*.

Il te faut :
- **Python 3.9 ou plus récent** :
  - macOS : `python3 --version` dans le Terminal. S'il manque, macOS propose de l'installer, sinon passe par https://www.python.org/downloads/.
  - Windows : installe Python depuis https://www.python.org/downloads/ en cochant « Add python.exe to PATH ». Vérifie ensuite avec `py --version`.
  - Linux : déjà présent sur la plupart des distributions.
- **git**, ou le bouton *Code → Download ZIP* de GitHub.

```bash
git clone https://github.com/ArthurArctique/Moodle-Bridge.git
cd Moodle-Bridge
python3 install.py
```

Sous Windows, lance `py install.py` à la place de `python3 install.py`.

L'assistant pose quelques questions. Chacune a une valeur par défaut : Entrée la garde.

1. **Ton établissement** : tape son nom, sa ville ou son sigle (« université de Rennes », « Lyon 2 »…), puis choisis-le dans la liste. S'il n'y est pas, colle l'adresse de n'importe quelle page de ton Moodle.
2. **Où ranger tes cours** : un nouvel environnement Obsidian, `~/Moodle`, ou un dossier de ton coffre s'il en trouve un. Si un autre de tes ordinateurs range déjà tes cours dans OneDrive ou iCloud, il propose ce dossier en premier ; sur Mac, demande-lui de le chercher. Voir [Un même dossier sur plusieurs ordinateurs](docs/configuration.md#un-même-dossier-sur-plusieurs-ordinateurs).
3. **Le coffre Obsidian** : le sous-dossier `Tableau de bord` de ton dossier de cours (« aucun » pour s'en passer).
4. **Une IA** pour ranger les fichiers ambigus et résumer les annonces : facultatif, voir [IA](#ia-facultative).
5. **La fréquence** de synchronisation : toutes les 2 h par défaut.
6. **La connexion à Moodle**, voir juste en dessous.
7. **Les cours à suivre** : tous par défaut, tu peux en exclure. Ceux qui apparaîtront plus tard sont ajoutés automatiquement, sauf si tu réponds non.
8. **Pour finir** : première synchronisation, synchronisation automatique, puis, si tu veux, l'application (macOS, Windows) et le skill pour tes agents IA.

Tu peux relancer `install.py` quand tu veux, par exemple pour ajouter des cours ou activer l'IA. L'installation est mise à jour sans rien perdre.

### Se connecter depuis le terminal

L'assistant choisit la méthode et affiche la marche à suivre :
- **avec un identifiant et un mot de passe propres à Moodle**, tu les tapes dans le terminal. Le mot de passe ne s'affiche pas pendant la saisie, c'est normal ;
- **avec une page de ton établissement** (CAS, ENT…), l'application n'est pas là pour recevoir la réponse de Moodle : il faut la copier depuis les outils de développement du navigateur. Compte une minute.

Le jeton va dans le même coffre-fort qu'avec l'application ; sous Linux, dans le trousseau de session. Pas à pas et cas particuliers : [docs/premiere-connexion.md](docs/premiere-connexion.md).

Si le jeton expire (`jeton refusé` dans l'accueil du coffre ou une notification), relance la connexion :

```bash
python3 scripts/moodle_bridge.py token --config ~/Moodle/.moodle-bridge/config.json
```

## Éditions

Prends la branche **`main`**, même sous Linux : c'est la seule à jour. Les autres sont des éditions réduites, restées à la version 1.1 du 31 octobre 2026.

| Branche | Contenu |
|---|---|
| **`main`** | tout : synchronisation, IA facultative, application (barre des menus de macOS, zone de notification de Windows), notes, skill pour agents IA |
| [`cli-ia`](../../tree/cli-ia) | synchronisation, IA facultative par ligne de commande, skill pour agents IA ; aucune interface |
| [`outil`](../../tree/outil) | synchronisation, rangement par section Moodle, coffre Obsidian ; aucune IA, aucune interface |
| [`skill`](../../tree/skill) | le skill seul, qui guide ton agent dans l'installation ; il conseille encore `cli-ia` |

## Lire tes données : le coffre Obsidian

Tout ce que produit Moodle Bridge est un dossier de fichiers ordinaires : tes documents, rangés par cours, et un **coffre Obsidian** dans `Tableau de bord/`.

| Note | Contenu |
|---|---|
| `Accueil` | « L'essentiel » (problèmes du pont, changements annoncés, semaine, examens, ce qui attend une action), puis la semaine à venir, les annonces récentes, les nouveaux documents, le tableau des matières |
| `Matières/<CODE>` | une note par matière : échéances, annonces, modalités de contrôle, notes, puis tout le contenu section par section (textes, documents, devoirs) |
| `Devoirs/<CODE> — <devoir>` | date limite, consignes, pièces jointes et lien de dépôt |
| `Échéances`, `Annonces`, `Documents`, `Modalités de contrôle` | les mêmes informations, tous cours confondus |
| `Notes` | tes notes en tableaux, par matière (édition `main`, si le relevé des notes est activé) |

Ces notes sont **déterministes** : aucune IA ne les écrit. Elles sont régénérées à chaque passage à partir de ce que Moodle renvoie, et réécrites seulement quand leur contenu change. Leurs propriétés (matière, date limite, statut…) servent aux recherches et aux bases d'Obsidian. Le résumé d'une annonce n'apparaît que si une IA l'a déjà fait. Une note encore « mystère » n'y montre jamais sa valeur.

**Tes propres notes ne sont jamais touchées**, même posées dans `Tableau de bord/` : le pont ne modifie et ne supprime que les notes qui portent sa propriété `genere_par: moodle-bridge`.

**[Obsidian](https://obsidian.md)** (gratuit) est le plus confortable pour naviguer dans ces données. Ouvre ton dossier de cours comme un *coffre* (*Ouvrir un dossier comme coffre*), puis la note `Tableau de bord/Accueil`. Tu y gagnes :
- des liens entre accueil, matières et devoirs, et vers chaque PDF et chaque page Moodle ;
- l'ouverture des PDF dans Obsidian même, pour lire sans changer d'application ;
- la recherche plein texte dans les consignes, les annonces et les modalités de contrôle de tous les cours ;
- tes propres notes à côté des cours, avec des liens vers les documents synchronisés ;
- la mise à jour en direct après chaque synchronisation.

**Obsidian n'est pas obligatoire.** Si tu ne l'as pas, les fichiers sont créés exactement pareil. Tu peux les ouvrir avec :
- **VS Code** : ouvre le dossier, puis `Ctrl+Maj+V` (`Cmd+Maj+V` sur Mac) affiche l'aperçu du Markdown ;
- **Typora**, **MarkText**, **Zettlr** ou tout autre éditeur Markdown ;
- ton explorateur de fichiers, pour les documents eux-mêmes : ils sont rangés dans des dossiers lisibles, un par cours.

Tes agents IA (Claude Code, Codex…) lisent aussi ces fichiers directement : voir [Agents IA](#agents-ia-skill).

## Architecture

```mermaid
flowchart LR
    M[(Moodle<br/>de ton établissement)] -- "API de l'appli mobile<br/>lecture seule" --> P

    subgraph O[Ton ordinateur]
        T([Tâche planifiée<br/>toutes les 2 h]) --> P[Moodle Bridge]
        J[[Coffre du système<br/>jeton]] -.-> P
        IA[[IA facultative<br/>Claude Code, Codex, Gemini, Ollama…]] -.-> P
        P --> D[📁 Dossier des cours<br/>un dossier par cours]
        P --> V[📒 Tableau de bord<br/>coffre Obsidian : accueil,<br/>matières, devoirs, notes]
        P --> S[(état .moodle-bridge)]
        S --> A[Application<br/>macOS, Windows]
    end

    D & V --> R[Obsidian, VS Code<br/>ou autre lecteur Markdown]
    D & V & S --> G[Tes agents IA<br/>via le skill]
```

1. **La tâche planifiée** lance Moodle Bridge toutes les 2 h. Selon le système, c'est launchd sur macOS, le Planificateur de tâches sur Windows et cron sur Linux. Un passage manqué, ordinateur éteint ou en veille, est rattrapé au réveil.
2. **Moodle Bridge** demande à Moodle ce qui a changé, avec le jeton rangé dans le coffre du système. Il télécharge les nouveaux documents et les range dans ton dossier.
3. **Le rangement** se fait par section Moodle, ou par séance (CM/TD/TP) avec l'aide d'une IA. Un fichier incertain va dans `_a_classer/` plutôt que dans un mauvais dossier.
4. **Le coffre Obsidian** est régénéré à chaque passage, sans IA. Ne modifie pas ses notes : les tiennes vont dans tes propres fichiers.
5. **Tu lis** le tout dans Obsidian ou VS Code. **Tes agents IA** y accèdent grâce au skill. **L'application** (barre des menus de macOS, zone de notification de Windows) affiche l'état et les nouveautés sans jamais contacter Moodle elle-même.

Le fonctionnement interne (état, règles de rangement, réglages) est décrit dans [skill/references/](skill/references/). Le détail des modules est dans [`docs/architecture.md` de la branche `outil`](../../blob/outil/docs/architecture.md), écrit pour la version 1.1.

## Au quotidien

Il n'y a rien à faire : la synchronisation tourne toute seule. Ouvre le panneau de l'application, ou la note `Accueil` du coffre, pour voir les nouveautés. Le bouton **Synchroniser** lance un passage tout de suite.

- **Un fichier dans `_a_classer/`** : déplace-le où tu veux, la synchronisation suivante le retrouve par son empreinte.
- **Un fichier mal rangé** : déplace-le aussi. Rien n'est retéléchargé.
- **Un nouveau semestre** : ses cours sont ajoutés automatiquement si le réglage est activé, dans le menu ⋯ de l'application ou avec `courses --auto on`. Sinon, choisis lesquels suivre dans l'onglet Essentiel, ou ajoute-les tous avec `courses --add-all`.
- **Les réglages** sont dans `.moodle-bridge/config.json` : voir [docs/configuration.md](docs/configuration.md).

Tout se fait aussi dans un terminal :

```bash
# remplace ~/Moodle par ton dossier de cours
python3 scripts/moodle_bridge.py sync    --config ~/Moodle/.moodle-bridge/config.json   # synchroniser maintenant
python3 scripts/moodle_bridge.py status  --config ~/Moodle/.moodle-bridge/config.json   # état, retard, fichiers à classer
python3 scripts/moodle_bridge.py courses --config ~/Moodle/.moodle-bridge/config.json   # cours suivis, et comment en ajouter
python3 scripts/moodle_bridge.py texts   --config ~/Moodle/.moodle-bridge/config.json --mcc   # modalités de contrôle
```

Lance ces commandes depuis le dossier du dépôt. Si tu as téléchargé l'application, le pont est dans `~/Library/Application Support/Moodle Bridge/bridge` sur Mac, et dans `%LOCALAPPDATA%\moodle-bridge\bridge` sur Windows, où `py` remplace `python3`.

## IA (facultative)

Sans IA, chaque cours est rangé par section Moodle, ce qui suffit souvent. Avec une IA, les fichiers sont rangés par séance (`CM/CM01`, `TD/TD03`, `TP/TP02`…), même quand Moodle les présente autrement. Les annonces longues sont aussi résumées en quelques lignes.

Moodle Bridge n'a **aucune clé d'API à configurer**. Il passe par un outil installé sur ta machine :
- **avec ton compte** : **Claude Code** (abonnement Claude), **Codex** (compte ChatGPT) ou **Gemini** (compte Google) ;
- **sur ton ordinateur**, sans rien envoyer : **Ollama**, **LM Studio** ou **Strata**, avec le modèle et le raisonnement de ton choix ;
- **toute autre commande** qui lit une demande et répond.

**Ce qui est envoyé**, sauf avec une IA locale : les noms des fichiers et des sections, l'arborescence du cours et le texte des annonces. Si tu actives les notes, chaque nouvelle note l'est aussi, pour en faire une énigme. Le contenu des documents n'est jamais envoyé. Un passage sans nouveauté ne consomme rien. Détails : [docs/ia.md](docs/ia.md).

### Changer d'IA ou de modèle

Trois façons, au choix :
- **Application** (macOS, Windows) : onglet **IA** du panneau. Clique sur une IA, puis choisis son modèle et, pour une IA locale, son raisonnement. Il manque quelque chose ? **Installer**, **Se connecter…** ou **Ajouter un modèle…** le fait dans un terminal, puis l'onglet se met à jour.
- **Double-clic** sur `Choisir-IA.command` (macOS) ou `Choisir-IA.bat` (Windows), à la racine du dépôt. Le lanceur montre l'état de chaque IA, propose de l'installer ou de s'y connecter, liste les modèles, puis fait un essai.
- **Terminal** : `python3 scripts/moodle_bridge.py ai` pose les mêmes questions ; `ai status`, `ai set --engine claude-cli --model sonnet` et `ai test` font chaque étape séparément.

Le modèle choisi sert à tout : rangement, résumés des annonces et énigmes des notes.

## Agents IA (skill)

Moodle Bridge peut installer un **skill**, c'est-à-dire un mode d'emploi pour Claude Code, Codex ou tout agent qui lit les fichiers `SKILL.md`. Ton agent sait alors :
- où sont tes cours, le coffre Obsidian et les réglages ;
- quelles commandes lancer ;
- quoi modifier selon ta demande.

Tu peux lui demander « qu'est-ce que j'ai à rendre cette semaine ? », « synchronise Moodle », « range ce fichier » ou « comment est calculée la note de cette UE ? ».

L'installation te le propose si Claude Code ou Codex est sur ton ordinateur. Pour l'ajouter plus tard, [dans un terminal](#au-quotidien) :

```bash
python3 scripts/moodle_bridge.py skill install --config ~/Moodle/.moodle-bridge/config.json --target claude   # ou codex, both
```

Pour un autre agent, utilise `--dest <dossier de skills de l'agent>`. Tu n'as pas encore installé Moodle Bridge ? [Ton agent peut s'en charger](#ou-confie-linstallation-à-ton-agent-ia).

## Application (macOS et Windows)

L'application affiche, dans la barre des menus de macOS ou la zone de notification de Windows :
- une icône d'état : à jour, en cours, en retard ou en échec. Au survol, elle dit où tu en es ; un clic droit propose de synchroniser ;
- le nombre de nouveaux documents ;
- un onglet **Essentiel** : nouveaux cours à suivre ou à ignorer, changements annoncés (report, annulation, salle…), échéances de la semaine, examens, problèmes du pont ;
- un panneau avec les derniers documents, les échéances et les annonces (résumé au clic) ;
- les nouvelles notes publiées sur Moodle, en « mystère » jusqu'à ce que tu cliques pour les découvrir (facultatif, `notes.enabled`) ;
- un onglet **IA** pour installer une IA, s'y connecter, et choisir son modèle et son raisonnement ;
- un bouton « Synchroniser », et un bouton « Coffre » qui ouvre l'accueil dans Obsidian.

Deux façons de l'avoir :
- **la télécharger**, déjà compilée, avec sa fenêtre d'installation, qui te guide de la recherche de ton Moodle à la première synchronisation : voir [Sur Mac](#sur-mac--télécharge-lapplication) ou [Sur Windows](#sur-windows--télécharge-lapplication) ;
- **la compiler** pendant `install.py`. Sur Mac, il faut les outils de développement d'Apple (`xcode-select --install`) ; sur Windows, rien de plus.

Si le jeton expire, « Renouveler le jeton… » ouvre une fenêtre de connexion. Voir [docs/application-macos.md](docs/application-macos.md) et [docs/application-windows.md](docs/application-windows.md).

## Sécurité et vie privée

- Le jeton reste dans le coffre-fort de ton système. Il n'est jamais écrit dans un fichier, ni dans les journaux, ni dans le coffre Obsidian ; seule exception, un Linux sans trousseau, où il va dans un fichier lisible par toi seul. Tous les liens sont nettoyés du jeton.
- Le mot de passe, si tu choisis cette méthode, sert une seule fois et n'est jamais stocké.
- Moodle Bridge ne parle qu'à ton Moodle. Il ne contacte une IA que si tu l'as choisi, et uniquement par l'outil que tu as désigné ; avec une IA locale, rien ne sort de ton ordinateur.
- Le dossier `.moodle-bridge/` (réglages, état, journaux) contient ton adresse Moodle et la liste de tes cours. Il est exclu de git par défaut : ne le publie pas.

## Désinstaller

[Dans un terminal](#au-quotidien) :

```bash
python3 scripts/moodle_bridge.py uninstall --config ~/Moodle/.moodle-bridge/config.json
```

Cette commande retire la synchronisation automatique et le jeton. Tes fichiers restent en place. Ensuite, si tu veux tout effacer :
- l'application : sur Mac, quitte-la (clic droit sur l'icône), puis mets-la à la corbeille ; sur Windows, `menubar uninstall` la supprime avec son raccourci ;
- le skill : supprime son dossier dans `~/.claude/skills` ou `~/.codex/skills` ;
- le reste : supprime le dossier du pont, puis `.moodle-bridge/` dans ton dossier de cours.

## Dépannage

Le panneau de l'application dit ce qui ne va pas. Dans un terminal, le premier réflexe est `status`, qui donne le dernier succès, le dernier échec et l'état de la tâche planifiée. Problèmes fréquents : [docs/depannage.md](docs/depannage.md).

Quelque chose casse ? Signale-le dans une *issue*.

## Licence

[MIT](LICENSE).

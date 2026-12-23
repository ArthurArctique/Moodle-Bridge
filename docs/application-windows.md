# Application de la zone de notification (Windows, édition `main`)

Une petite toque en bas à droite de l'écran, à côté de l'horloge. Un clic ouvre un panneau. Une fenêtre n'apparaît que pour installer Moodle Bridge ou te reconnecter à Moodle.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="img/windows-essentiel-sombre.png">
    <img src="img/windows-essentiel-clair.png" width="42%" alt="Onglet Essentiel de l'application, avec des données fictives">
  </picture>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="img/windows-notes-sombre.png">
    <img src="img/windows-notes-clair.png" width="42%" alt="Onglet Notes, avec une note mystère, données fictives">
  </picture>
</p>

> [!NOTE]
> L'application a été essayée sur un seul PC (Windows 11, Python 3.11 et 3.13), avec un faux Moodle. Si quelque chose casse chez toi, raconte-le dans une *issue*.

## Où est l'icône ?

Windows range les nouvelles icônes derrière la petite flèche **^**, à gauche de l'horloge. Pour garder celle-ci toujours visible, fais-la glisser de là vers la barre des tâches, ou active-la dans *Paramètres → Personnalisation → Barre des tâches → Autres icônes de la barre d'état système*.

- **Clic** : ouvre ou ferme le panneau. Échap ou un clic ailleurs le ferme aussi.
- **Clic droit** : synchroniser, ajouter un Moodle, ouvrir à l'ouverture de session, quitter.
- **Pastille** : nombre de nouveaux documents (bleu) ou de notes à découvrir (rose), synchronisation en cours (bleu), en retard (orange), en échec (rouge). Au survol, l'infobulle dit pourquoi.

L'icône ne s'affiche pas ? Cherche « Moodle Bridge » dans le menu Démarrer et relance-la. Le journal de l'application est dans `%LOCALAPPDATA%\moodle-bridge\logs\app.log`.

## Ce qu'elle affiche

Les mêmes onglets que sur Mac : **Essentiel**, **Documents**, **À venir**, **Annonces**, **Notes**, **Passages** et **IA**. Ils sont décrits dans [la page de l'application macOS](application-macos.md#ce-quelle-affiche). Le thème clair ou sombre suit celui de Windows.

Le panneau **ne contacte jamais Moodle** : il lit l'état que Moodle Bridge écrit dans `%LOCALAPPDATA%\moodle-bridge\Cache\` à chaque passage, et ne fait que lancer des commandes du pont. Une seule application sert toutes les installations du PC.

Une installation faite sur un autre ordinateur n'apparaît pas, même si son dossier est partagé par OneDrive : son état reste sur l'ordinateur qui synchronise. Pour la suivre d'ici aussi, installe Moodle Bridge sur ce PC avec le même dossier : voir [Un même dossier sur plusieurs ordinateurs](configuration.md#un-même-dossier-sur-plusieurs-ordinateurs).

## Installation

Il faut Windows 10 ou 11 et Python 3.9 ou plus récent, installé depuis https://www.python.org/downloads/. Celui du Microsoft Store ne convient pas : Windows isole les fichiers qu'il écrit, et l'application ne les verrait pas.

### Télécharger l'application (le plus simple)

1. Télécharge [Moodle-Bridge-Windows.exe](https://github.com/ArthurArctique/Moodle-Bridge/releases/latest/download/Moodle-Bridge-Windows.exe) et ouvre-le.
2. Windows affiche « Windows a protégé votre ordinateur », parce que l'application n'est pas signée. Clique sur **Informations complémentaires**, puis sur **Exécuter quand même**.
3. La fenêtre d'installation s'ouvre (voir plus bas).

L'application se copie dans `%LOCALAPPDATA%\Programs\Moodle Bridge` et ajoute un raccourci au menu Démarrer : tu peux supprimer le fichier téléchargé. Elle embarque le pont et le recopie dans `%LOCALAPPDATA%\moodle-bridge\bridge`, d'où la tâche planifiée le lance. Aucun droit d'administrateur n'est nécessaire.

**Mettre à jour** : ouvre le nouveau fichier téléchargé. Il remplace l'application, même ouverte. Tes réglages, tes cours et ton jeton ne bougent pas.

### La compiler depuis le dépôt

L'assistant (`py install.py`) la propose à la fin de l'installation. Sinon, dans PowerShell :

```powershell
py scripts\moodle_bridge.py menubar install
```

- Elle est **compilée sur ta machine** en quelques secondes, avec le compilateur C# livré avec Windows : rien d'autre à installer.
- Elle s'installe au même endroit et se lance. Sa fenêtre d'installation lance alors le pont du dépôt.
- Après une mise à jour du dépôt (`git pull`), relance la même commande pour recompiler.
- `menubar uninstall` la supprime, avec son raccourci.

**Ouverture à l'ouverture de session** : menu ⋯ du panneau, ou clic droit sur l'icône. Elle n'est pas activée d'office.

**Nouveaux cours** : le même menu ⋯ permet de les ajouter automatiquement, ou d'arrêter. Voir [Les nouveaux cours](configuration.md#les-nouveaux-cours).

## La fenêtre d'installation

Elle s'ouvre au premier lancement s'il n'existe encore aucune installation, et à tout moment par « Ajouter un Moodle… ». Les étapes sont celles de [l'application macOS](application-macos.md#la-fenêtre-dinstallation), à quelques différences près :

- **Dossiers** : les dossiers que Moodle Bridge range déjà sont cherchés dès l'ouverture, dans OneDrive, iCloud et les autres services en ligne, dans Documents, sur le Bureau et autour de tes coffres Obsidian. Un nouveau dossier dans OneDrive est signalé.
- **IA** : **Installer** lance la commande officielle de l'outil dans PowerShell, où elle est affichée avant d'être lancée.
- **Connexion** : l'application ne prend l'adresse `moodlemobile://` que le temps de la connexion, puis la rend. Le jeton va dans le Gestionnaire d'identification de Windows.
- **Options** : la synchronisation automatique passe par le Planificateur de tâches, dossier « MoodleBridge ».

## Refaire les captures

```powershell
py windows\demo\render.py <dossier>
```

Le script compile l'application en mode démo (`windows/demo/Demo.cs`) et enregistre chaque écran, en clair et en sombre, avec des données fictives. Les images de cette page sont `panneau-essentials-*.png` et `panneau-notes-*.png`. Ni l'état du pont ni l'application installée ne sont touchés.

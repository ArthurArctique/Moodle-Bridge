# Dépannage

Dans les commandes ci-dessous, remplace `~/Moodle` par ton dossier de cours. Sous Windows, utilise `py` à la place de `python3`.

## Le premier réflexe : `status`

```bash
python3 scripts/moodle_bridge.py status --config ~/Moodle/.moodle-bridge/config.json --check-token
```

Il indique :
- la dernière synchronisation réussie et le **dernier échec** avec sa raison ;
- le nombre de fichiers par état et ceux à classer ;
- l'état de la **tâche planifiée** ;
- la validité du **jeton**.

Journaux :

| Journal | Où |
|---|---|
| journal du pont | `~/Moodle/.moodle-bridge/logs/sync.log` |
| sortie de la tâche planifiée | macOS : `~/Library/Logs/moodle-bridge/` ; Windows : `%LOCALAPPDATA%\moodle-bridge\logs\` ; Linux : `~/.local/share/moodle-bridge/logs/` |

## Problèmes fréquents

| Symptôme | Cause et solution |
|---|---|
| « jeton refusé » (`invalidtoken`, `invalidtimedtoken`) | Le jeton a expiré ou a été révoqué. Relance `token` : voir [premiere-connexion.md](premiere-connexion.md). |
| « identifiant ou mot de passe refusé » alors qu'ils sont justes | Ton établissement passe par une page de connexion unique : `token --method browser`. |
| À l'installation, ton Moodle est refusé ou ne répond pas | Appli mobile non autorisée, protection anti-robots, Moodle réservé au réseau de l'établissement : voir [Et si mon Moodle refuse le pont ?](premiere-connexion.md#et-si-mon-moodle-refuse-le-pont-) |
| Depuis la rentrée, plus rien de nouveau | Certains Moodle changent d'adresse chaque année. Ajoute celui de la nouvelle année (« Ajouter un Moodle… », ou `install.py`) dans un nouveau dossier : l'ancien garde ses fichiers. |
| Des documents en double, ou « à classer » alors qu'ils étaient déjà rangés | L'installation a été faite dans un dossier neuf, à côté de celui qu'un autre ordinateur range déjà. Relance-la et choisis le dossier existant : voir [Un même dossier sur plusieurs ordinateurs](configuration.md#un-même-dossier-sur-plusieurs-ordinateurs). Retire ensuite celle en trop (`uninstall --config <dossier en trop>/.moodle-bridge/config.json`), puis ses copies. |
| « Moodle inaccessible : HTTP 503 » ou maintenance | Moodle est indisponible. Le passage suivant réessaiera tout seul. |
| `CERTIFICATE_VERIFY_FAILED`, « le certificat n'est pas reconnu » (macOS) | Le Python de python.org n'a pas encore ses certificats : lance *Applications → Python 3.x → Install Certificates.command*. |
| Des fichiers dans `_a_classer/` | Normal : le pont préfère ne pas deviner. Déplace-les dans le bon dossier, la synchronisation suivante les retrouve par leur empreinte. |
| Un nouveau cours « non configuré », ou « pas encore suivi » | Il attend ta réponse : **Suivre** ou **Ignorer** dans l'onglet Essentiel, ou `courses --add-all`. Pour que les suivants s'ajoutent tout seuls : « Ajouter automatiquement les nouveaux cours », dans le menu ⋯ ou avec `courses --auto on`. |
| Un cours dont je ne veux pas a été ajouté | **Ne plus suivre**, dans l'onglet Essentiel, pendant une semaine ; ensuite, `courses --ignore ID`. Ses fichiers déjà rangés restent en place. |
| « claude indisponible », « Not logged in » | La commande d'IA n'est pas connectée : `claude auth login` ou `codex login`. En attendant, les fichiers ambigus vont dans `_a_classer/`. |
| Codex : « model is not supported » | Choisis un modèle de la liste avec `ai` ou l'onglet IA : ce sont ceux de ton compte. |
| Les vidéos ne sont pas téléchargées | Volontaire : elles sont listées avec leur lien Moodle (`exclude.list_only_mimetypes`). |
| Obsidian : « Unable to find a vault » | Le dossier n'a jamais été ouvert comme coffre : dans Obsidian, *Ouvrir un dossier comme coffre*, puis choisis le dossier des cours (ou celui qui contient `vault.dir`). |
| Une note du coffre a disparu | Le pont supprime ses propres notes devenues sans objet (devoir retiré de Moodle, matière qui n'est plus suivie). Les tiennes, sans la propriété `genere_par: moodle-bridge`, ne sont jamais touchées. |
| Une IA que je viens d'installer reste « non installée » | Clique sur **Actualiser** (↻). Si rien ne change, ferme la fenêtre d'installation de l'outil, puis essaie sa commande dans un nouveau terminal. |
| IA locale : « pas de réponse en 900 s » | Le modèle est trop gros pour ton ordinateur, ou réfléchit trop longtemps : prends-en un plus petit, ou le raisonnement *Aucun* ou *Léger*. |
| « le moteur de LM Studio s'arrête tout seul avec ce modèle » | Essaie ce modèle dans LM Studio. S'il échoue aussi, choisis un autre moteur dans ses réglages (*Runtime*), ou un autre modèle. |
| L'IA ne répond plus, ou je veux un autre modèle | Voir [Changer de modèle](ia.md#changer-de-modèle) : l'onglet IA de l'application, `Choisir-IA`, ou `ai test` pour un essai. |

## La synchronisation automatique ne tourne pas

### macOS

`schedule status` doit indiquer `loaded: true`.

Si le journal de la tâche contient `Operation not permitted`, macOS refuse à Python, lancé en arrière-plan, l'accès au dossier des cours. C'est fréquent dans *Documents*, *Bureau*, iCloud Drive ou OneDrive. Deux solutions :
- donne l'accès dans *Réglages Système → Confidentialité et sécurité → Accès complet au disque* à l'interpréteur Python indiqué par `schedule status` ;
- ou choisis un dossier de cours hors de ces emplacements, comme `~/Moodle`.

S'il contient `Resource deadlock avoided`, OneDrive ou iCloud ne garde plus les réglages qu'en ligne, et macOS refuse à une tâche en arrière-plan de les retélécharger. La version 1.3 règle ce problème : mets Moodle Bridge à jour.

### Windows

Ouvre le *Planificateur de tâches*, puis le dossier **MoodleBridge**. La colonne « Résultat de la dernière exécution » doit valoir `0x0`.
- La tâche tourne avec `pythonw.exe`, sans fenêtre, sous ton compte, à l'ouverture de session puis à intervalle régulier.
- Si Python a été réinstallé ailleurs, relance `schedule install`.
- Le Python du Microsoft Store ne convient pas : Windows isole les fichiers qu'il écrit. Installe celui de https://www.python.org/downloads/.
- L'icône n'apparaît pas : elle est derrière la petite flèche **^**, voir [Où est l'icône ?](application-windows.md#où-est-licône-).

### Linux

`crontab -l` doit contenir deux lignes terminées par `# moodle-bridge:…`. Le service cron doit être actif : `systemctl status cron`, ou `cronie` selon la distribution.

## Repartir de zéro sans perdre ses fichiers

1. `uninstall --config …` retire la tâche et le jeton.
2. Supprime le dossier `.moodle-bridge/` du dossier des cours.
3. Relance `install.py` avec le même dossier.

Les fichiers déjà présents sont reconnus par leur empreinte et ne sont pas retéléchargés.

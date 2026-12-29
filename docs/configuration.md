# Réglages

Les réglages d'une installation sont dans `<dossier des cours>/.moodle-bridge/config.json`. Le plus simple pour les modifier est de **relancer `install.py`** : il reprend l'installation existante. Pour aller plus loin, édite le fichier : c'est du JSON, et toute clé absente garde sa valeur par défaut. Lance ensuite `status` pour vérifier que le fichier est toujours lisible.

## Les cours

Chaque cours suivi a une entrée sous `courses`, repérée par son identifiant Moodle (`courses --json` les liste) :

```json
"courses": {
  "1234": {"dest": "Algèbre", "code": "ALG", "mode": "mirror", "name": "Algèbre linéaire"},
  "5678": {"dest": "Biologie/Cellulaire", "code": "BIO", "mode": "classify"},
  "9999": {"skip": true}
}
```

| Clé | Rôle |
|---|---|
| `dest` | dossier du cours, relatif au dossier des cours ; il peut déjà exister et contenir tes fichiers |
| `code` | nom court affiché dans le tableau de bord |
| `mode` | `mirror` : un sous-dossier par section Moodle. `classify` : dossiers par séance (`CM/CM01`, `TD/TD03`…), avec l'IA pour les cas ambigus |
| `skip` | `true` pour ne plus suivre ce cours |
| `routes` | envoyer certaines sections vers un autre dossier, par exemple `[{"sections": "^TP", "dest": "Info/TP", "code": "TP"}]` (expression régulière sur le nom de la section) |

### Les nouveaux cours

`add_new_courses` décide de ce qui arrive quand un cours apparaît sur Moodle après l'installation :

- `true` : il est suivi dès la synchronisation qui le découvre, dans un dossier à son nom et dans le mode de `default_mode`. C'est le choix proposé à l'installation.
- `false` (valeur par défaut d'une installation plus ancienne) : rien n'est téléchargé, il attend ta réponse dans l'onglet Essentiel de l'application.

Le réglage se change dans le menu ⋯ de l'application, « Ajouter automatiquement les nouveaux cours », ou en ligne de commande :

| Commande | Effet |
|---|---|
| `courses --auto on` ou `--auto off` | activer ou arrêter l'ajout automatique |
| `courses --follow ID` | suivre ce cours, même ignoré jusqu'ici |
| `courses --ignore ID` | ne plus le suivre ; ses fichiers déjà rangés restent en place |
| `courses --add-all` | ajouter d'un coup tous ceux qui attendent |

Un cours ignoré ou décoché n'est jamais ajouté automatiquement.

## Le rangement par séance (`classify`)

| Clé | Rôle |
|---|---|
| `classify.rules` | tes conventions, en quelques phrases, données telles quelles à l'IA |
| `classify.new_dir_patterns` | dossiers que l'IA a le droit de créer (expressions régulières) ; les dossiers existants sont toujours permis |
| `classify.min_confidence` | en dessous de ce niveau (0,8 par défaut), le fichier va dans `_a_classer/` |
| `classify.inbox` | nom du dossier d'attente (`_a_classer`) |
| `overrides` | corrections durables : `"<cours>/<activité>/<fichier>": "TD/TD07"`, avec la clé lue dans `state.json` |

Le moteur d'IA lui-même est décrit dans [ia.md](ia.md).

## Documents et code séparés

Par défaut, tous les fichiers d'une séance sont ensemble. Si tu lis tes sujets dans Obsidian et que tu travailles dans un éditeur de code (Positron, RStudio, VS Code…), tu peux les répartir entre deux dossiers jumeaux, au même chemin :

```text
Coffre/BIO/TP/TP04/sujet.pdf      à lire, dans Obsidian
Code/BIO/TP/TP04/mesures.csv      à ouvrir, dans ton éditeur de code
Code/BIO/TP/TP04/script.R
```

```json
"twin": {"documents": "Coffre", "code": "Code"}
```

| Clé | Rôle |
|---|---|
| `twin.documents` | dossier des documents, relatif au dossier des cours ; sont concernés les cours dont le `dest` est dedans (ici `"dest": "Coffre/BIO"`) |
| `twin.code` | dossier des données et des scripts ; il est créé au besoin |
| `twin.document_extensions` | extensions qui restent avec les documents : PDF, Word, diaporamas, tableurs, images, audio, vidéo, pages web, Markdown. Tout le reste va dans `twin.code` |

- La séance est choisie comme d'habitude ; seul le côté dépend du fichier. Ceux qui attendent dans `_a_classer/` restent tous avec les documents.
- Les fichiers déjà rangés ne bougent pas quand tu actives le réglage. Déplace-les toi-même : la synchronisation suivante les retrouve, d'un côté comme de l'autre.
- Si plusieurs ordinateurs partagent le dossier, active le réglage sur chacun. Des données rangées avec les documents par un ordinateur qui ne l'a pas sont remises du bon côté, sans jamais remplacer un fichier.
- Dans Obsidian, le plugin [Open in Positron](https://github.com/ArthurArctique/open-in-positron) ajoute un bouton aux dossiers qui ont un jumeau, pour l'ouvrir dans l'éditeur.

## Ce qui est téléchargé

| Clé | Défaut | Rôle |
|---|---|---|
| `exclude.list_only_mimetypes` | `["video/"]` | listés dans le tableau de bord avec leur lien Moodle, jamais téléchargés |
| `exclude.max_size_mb` | `200` | fichiers plus lourds seulement listés |
| `exclude.modnames` | pages, livres, leçons, SCORM… | activités web ignorées comme fichiers ; le texte des pages est quand même conservé |

## Le coffre Obsidian

| Clé | Défaut | Rôle |
|---|---|---|
| `vault.dir` | `Tableau de bord` | dossier des notes générées, relatif au dossier des cours (`null` : aucun coffre) |
| `vault.title` | `Moodle` | titre de la note d'accueil |
| `index.news_days` | `7` | durée d'affichage d'un nouveau fichier et d'une annonce dans l'accueil |
| `index.announcements_per_course` | `5` | annonces récentes relevées par cours |

Le coffre contient `Accueil`, une note par matière (`Matières/`), une par devoir (`Devoirs/`), puis `Échéances`, `Annonces`, `Documents`, `Modalités de contrôle` et `Notes`. Il est écrit sans IA : voir [Lire tes données](../README.md#lire-tes-données--le-coffre-obsidian).

- **Une matière** correspond à un cours suivi, avec son `code`. Une route (`routes`) qui envoie des sections hors du dossier du cours devient une matière à part : par exemple les séances d'insertion professionnelle hébergées dans le cours Moodle d'un autre module. Une route vers un sous-dossier du cours reste dans la même matière.
- **Les liens vers les fichiers** sont relatifs quand le fichier est dans le coffre Obsidian (le dossier, ou son premier parent, qui contient `.obsidian`) : Obsidian les ouvre lui-même. Sinon, ce sont des liens `file://`.
- `vault.dir` peut être hors du dossier des cours (chemin absolu, ou `../Mon coffre/Moodle`) : par exemple un coffre Obsidian réservé à Moodle, à côté de tes cours.

### L'ancien index et les textes

| Clé | Défaut | Rôle |
|---|---|---|
| `index.path` | `null` | ancien tableau de bord en un seul fichier (`Moodle.md`), conservé pour les installations antérieures au coffre |
| `texts.dir` | `.moodle-bridge/textes` | un fichier Markdown par cours avec ses textes bruts ; le coffre les reprend déjà dans les notes des matières |
| `texts.mcc_title`, `texts.mcc_content` | motifs français | repérage des modalités de contrôle, à adapter pour un Moodle dans une autre langue |
| `texts.enabled` | `true` | `false` : ne conserver aucun texte |

## Un même dossier sur plusieurs ordinateurs

Un dossier de cours placé dans OneDrive, iCloud ou un autre service en ligne peut servir à plusieurs ordinateurs. Installe Moodle Bridge sur le deuxième : il trouve ce dossier et le propose en premier (sur Mac, après un clic sur « Chercher celui d'un autre ordinateur… »).

Le deuxième reprend du premier les cours, les dossiers, les règles, les corrections et le suivi : rien n'est téléchargé ni classé une seconde fois. Ensuite :

- **les documents sont communs** : ce que l'un range, l'autre le reconnaît à son empreinte ;
- **les réglages sont séparés** : ceux du premier restent dans `.moodle-bridge/`, ceux des suivants vont dans `.moodle-bridge-<nom de l'ordinateur>/`, avec leur suivi et leurs textes. Une règle ajoutée sur l'un ne passe pas sur l'autre. La connexion à Moodle et l'IA se choisissent aussi sur chacun ;
- **les notes Obsidian aussi** : le deuxième écrit les siennes dans « Tableau de bord (nom de l'ordinateur) » si « Tableau de bord » est déjà pris.

Les deux peuvent synchroniser automatiquement. Un document tout juste paru peut arriver en double seulement si les deux passent au même moment, avant que le service en ligne ait transmis le fichier.

`computer` note l'ordinateur auquel appartiennent des réglages : ne recopie pas un `config.json` d'un ordinateur à l'autre, passe par l'installation. `find-env` liste les dossiers déjà rangés, et `find-env <dossier>` dit si un dossier l'est.

## La synchronisation automatique

| Clé | Défaut | Rôle |
|---|---|---|
| `schedule.interval_minutes` | `120` | intervalle entre deux passages |
| `notify` | `true` | notifications du système (nouveaux fichiers, jeton expiré, modalités de contrôle modifiées) |

Après avoir changé l'intervalle, réinstalle la tâche : `schedule install`. `schedule uninstall` arrête la synchronisation automatique ; `schedule kick` lance un passage tout de suite.

## Les notes (édition `main`, macOS et Windows)

Désactivé par défaut. Quand une note est publiée sur Moodle, l'application l'annonce en **mystère** : un emoji, une couleur et une énigme choisis par l'IA, sans la valeur. Tu la découvres d'un clic.

1. Dans `config.json` : `"notes": {"enabled": true}`.
2. Relevé automatique, toutes les 15 min par défaut (`notes.interval_minutes`) : `notes schedule install --config …`.
3. Vérifier : `notes status --config …`. Au premier relevé, les notes déjà publiées sont seulement mémorisées.

| Clé | Rôle |
|---|---|
| `notes.exclude_modules` | activités jamais suivies : quiz d'entraînement, présence, SCORM… |
| `notes.exclude_items`, `notes.include_items` | filtres sur le nom de l'élément (expressions régulières) ; l'inclusion l'emporte |
| `notes.mystery.enabled` | `false` : notification sans énigme, avec 🎁 gris |
| `notes.workbook` | report facultatif de chaque note découverte dans un classeur Excel : `path`, `sheet` et `map`, que `notes items` aide à remplir. La feuille doit avoir une colonne « Élément » et des colonnes « Note 1 », « Note 2 »… ; seule la case visée change, jamais une formule. `notes setup` installe une fois openpyxl dans un Python dédié |

## Pour les agents IA

La liste complète des clés, avec les supports de cours envoyés vers Zotero et le relevé des notes, est dans [skill/references/fonctionnement.md](../skill/references/fonctionnement.md).

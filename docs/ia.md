# IA (facultative)

Moodle Bridge fonctionne très bien sans IA : la synchronisation et le coffre Obsidian n'en ont jamais besoin. Si tu en branches une, elle sert à **trois choses seulement** :

1. **Ranger les fichiers ambigus** des cours en mode `classify`. Moodle range souvent « TP du 1er octobre » ou « Supports 2026 » là où tu voudrais `TD/TD03` ou `CM/CM02`. Les règles sûres passent d'abord : fichier déjà présent, voisins déjà rangés, séance évidente (« TD2 » dans le nom de l'activité → `TD/TD02`), corrections. L'IA ne tranche que ce qui reste, et sa réponse est vérifiée : dossier autorisé, sous le cours, confiance suffisante. Sinon, le fichier va dans `_a_classer/`.
2. **Résumer les annonces longues** en quelques lignes, dans le coffre Obsidian et dans l'application.
3. **Habiller les notes mystère** (édition `main`) : un emoji, une couleur et une énigme.

## Quelle IA choisir ?

| | Avec ton compte | Sur ton ordinateur |
|---|---|---|
| Outils | **Claude Code**, **Codex**, **Gemini** | **Ollama**, **LM Studio**, **Strata** |
| Il te faut | un abonnement Claude, un compte ChatGPT ou un compte Google | un modèle téléchargé : 3 à 4 Go pour un petit, qui suffit |
| Ce qui sort de ton ordinateur | des noms de fichiers et le texte des annonces ([détail](#confidentialité-et-coût)) | rien |
| Vitesse | rapide | selon ton ordinateur et le modèle : de quelques secondes à plusieurs minutes par demande |

Tu as déjà un de ces comptes ? Prends l'outil qui va avec, c'est le plus simple. Tu préfères que rien ne sorte de ton ordinateur ? Prends une [IA locale](#ia-locales--ollama-lm-studio-strata), par exemple Ollama.

Dans tous les cas, **aucune clé d'API** à créer ni à stocker : Moodle Bridge passe par un outil installé sur ta machine.

## Changer de modèle

Pas besoin d'éditer de fichier. Trois façons, au choix :

### Dans l'application (macOS, Windows)

Panneau **Moodle Bridge** → onglet **IA**. L'étape « IA » de la fenêtre d'installation propose les mêmes choix.
- Chaque outil affiche son état : *connecté* ou *prêt*, *non connecté*, *aucun modèle*, *non installé*.
- **Installer** lance la commande officielle de l'outil, dans PowerShell sous Windows et dans le Terminal sous macOS. Elle est affichée avant d'être lancée. La même fenêtre te propose ensuite ce qui manque : la connexion à ton compte, ou un premier modèle.
- **Clique sur une IA** pour l'utiliser. Si elle n'est pas connectée, un terminal s'ouvre pour la connexion : suis les indications, souvent une page de connexion dans le navigateur.
- **Modèle** : pour Claude Code, Haiku (rapide et économique, recommandé), Sonnet ou Opus ; pour Codex et Gemini, les modèles de ton compte, avec pour Gemini le plus léger des Flash en tête (recommandé) ; pour une IA locale, les modèles que tu as téléchargés.
- **Raisonnement** : pour une IA locale, si le modèle laisse le choix. Voir [Quel raisonnement ?](#quel-raisonnement-)
- **Ajouter un modèle…** ouvre le choix et le téléchargement de l'IA locale dans un terminal. Quand elle est arrêtée, le bouton est **Changer de modèle…** : il la démarre le temps de lire ses modèles.
- **Tester** fait un appel minimal et affiche le temps de réponse et le modèle réellement servi.
- **Actualiser** (↻) revérifie les outils. C'est automatique après **Installer** ou **Se connecter…**, et quand tu reviens sur la fenêtre d'installation.
- **Dans le terminal…** ouvre le choix pas à pas, utile pour « Autre commande ».

### Avec le lanceur, sous macOS ou Windows

Double-clique sur **`Choisir-IA.command`** (macOS) ou **`Choisir-IA.bat`** (Windows), à la racine du dossier de Moodle Bridge. Une fenêtre de terminal :
1. montre le réglage actuel et l'état de chaque IA ;
2. propose de l'installer ou de s'y connecter si besoin ;
3. liste les modèles disponibles et leurs niveaux de raisonnement ;
4. enregistre ton choix et propose un essai.

Sous macOS, si le Finder refuse d'ouvrir le fichier la première fois : clic droit → *Ouvrir*.

### Dans un terminal

```bash
python3 scripts/moodle_bridge.py ai                                     # questions pas à pas
python3 scripts/moodle_bridge.py ai status                              # IA utilisée, installées, connectées
python3 scripts/moodle_bridge.py ai install --engine ollama             # l'installer par sa commande officielle
python3 scripts/moodle_bridge.py ai login --engine codex-cli            # se connecter
python3 scripts/moodle_bridge.py ai add-model --engine ollama           # télécharger un modèle
python3 scripts/moodle_bridge.py ai models --engine ollama              # modèles et niveaux de raisonnement
python3 scripts/moodle_bridge.py ai set --engine ollama --model qwen3.5:4b --reasoning off
python3 scripts/moodle_bridge.py ai set --engine claude-cli --model sonnet
python3 scripts/moodle_bridge.py ai set --engine codex-cli              # modèle par défaut de Codex
python3 scripts/moodle_bridge.py ai set --engine none                   # plus d'IA
python3 scripts/moodle_bridge.py ai test                                # essai
```

Sous Windows, remplace `python3` par `py`. `--config <dossier des cours>/.moodle-bridge/config.json` n'est nécessaire que si tu as plusieurs installations.

Le choix vaut pour tout : rangement, résumés et énigmes. Un réglage particulier des résumés (`summaries`) ou des énigmes (`notes.mystery`) est retiré à cette occasion, pour qu'ils suivent ton choix.

## IA locales : Ollama, LM Studio, Strata

| Outil | Pour qui | Ajouter un modèle |
|---|---|---|
| [Ollama](https://ollama.com) | pour commencer simplement | `ollama pull qwen3.5:4b`, ou un autre modèle de [sa bibliothèque](https://ollama.com/library) |
| [LM Studio](https://lmstudio.ai) | une application pour chercher et essayer des modèles | depuis LM Studio, ou `lms get` |
| [Strata](https://github.com/Niko1221/Strata) | de gros modèles, avec une carte graphique récente ou une puce Apple | `strata launch`, puis enregistre tes choix comme préréglage : c'est lui que le pont lance |

**Quel modèle ?** Un petit, de 3 à 9 milliards de paramètres (« 4B », « 8B »…), suffit pour ranger des fichiers et résumer des annonces.

### Quel raisonnement ?

Certains modèles réfléchissent avant de répondre. L'application propose les niveaux que ton modèle accepte : *Aucun*, *Léger*, *Moyen*, *Élevé*… Plus de raisonnement donne une réponse plus fine, mais bien plus lente. Le niveau marqué **conseillé** suffit ici. *Par défaut du modèle* laisse le modèle décider.

### Ce que fait le pont

- Il démarre l'outil et charge le modèle le temps d'un passage, puis arrête ce qu'il a démarré. Un outil ou un modèle que tu utilisais déjà reste en marche.
- Il ne télécharge jamais de modèle pendant une synchronisation : tu choisis et tu télécharges, lui s'en sert.
- Il refuse les modèles « cloud » d'Ollama, qui tournent sur les serveurs d'Ollama et non sur ton ordinateur.
- Il laisse au moins 15 minutes au modèle pour répondre. Au-delà, les fichiers ambigus vont dans `_a_classer/`.

Deux particularités :
- **LM Studio** : son service peut rester ouvert en arrière-plan après un passage, sans modèle chargé. Si « Require Authentication » est activé (*Developer → Server Settings*), désactive-le, ou donne ton jeton dans la variable d'environnement `LM_API_TOKEN`.
- **Strata** : si un modèle y tourne déjà, le pont s'en sert tel quel, même s'il vient d'un autre préréglage.

## Commandes d'installation

**Installer** et `ai install` lancent ces commandes officielles. Tu peux aussi les lancer toi-même, puis cliquer sur **Actualiser**.

| Outil | Windows (PowerShell) | macOS, Linux | Connexion |
|---|---|---|---|
| [Claude Code](https://code.claude.com/docs/en/setup) | `irm https://claude.ai/install.ps1 \| iex` | `curl -fsSL https://claude.ai/install.sh \| bash` | `claude auth login` |
| [Codex](https://github.com/openai/codex) | `irm https://chatgpt.com/codex/install.ps1 \| iex` | `curl -fsSL https://chatgpt.com/codex/install.sh \| sh` | `codex login` |
| [Antigravity CLI](https://antigravity.google) (Gemini) | `irm https://antigravity.google/cli/install.ps1 \| iex` | `curl -fsSL https://antigravity.google/cli/install.sh \| bash` | ouvre `agy` une fois |
| [Ollama](https://ollama.com/download) | `irm https://ollama.com/install.ps1 \| iex` | `curl -fsSL https://ollama.com/install.sh \| sh` | — |
| [LM Studio](https://lmstudio.ai/download) | `irm https://lmstudio.ai/install.ps1 \| iex` | `curl -fsSL https://lmstudio.ai/install.sh \| bash` | — |
| [Strata](https://github.com/Niko1221/Strata) | voir sa page | voir sa page (Mac à puce Apple) | — |

**Gemini** : pour les comptes Google gratuits et Google One, Gemini passe depuis juin 2026 par Antigravity CLI, la commande `agy`. Avec une offre payante ou une clé d'API, Gemini CLI (`npm install -g @google/gemini-cli`) convient aussi : Moodle Bridge la prend quand `agy` est absent. Seul le passage par Antigravity a été essayé.

## Réglages à la main

Le plus simple est de passer par [Changer de modèle](#changer-de-modèle). Dans `config.json` :

| `classify.engine` | Commande | Compte utilisé | Modèle par défaut |
|---|---|---|---|
| `claude-cli` | Claude Code (`claude`) | abonnement Claude | `haiku`, demandé sous le nom `claude-haiku-5-5` : l'alias de Claude Code sert parfois encore un Haiku plus ancien |
| `codex-cli` | Codex (`codex`) | compte ChatGPT ou clé OpenAI déjà configurée | celui de Codex : indique un petit modèle disponible pour ton compte dans `classify.model` |
| `gemini-cli` | Antigravity CLI (`agy`), sinon [Gemini CLI](https://github.com/google-gemini/gemini-cli) (`gemini`) | compte Google ; offre payante ou clé d'API pour Gemini CLI | celui de la commande : l'onglet IA et `ai` proposent d'abord le plus léger des Flash |
| `ollama`, `lmstudio`, `strata` | `ollama`, `lms`, `strata` | aucun | aucun : `classify.model` est obligatoire |
| `command` | n'importe quelle commande qui lit la demande sur son entrée standard et répond sur sa sortie | — | `classify.model`, remplacé dans `{model}` |
| `none` | — | — | — |

`classify.reasoning` est le niveau de raisonnement d'une IA locale : `off`, `low`, `medium`, `high`… selon le modèle (`ai models` les donne). Vide, c'est celui du modèle.

```json
"classify": {"engine": "claude-cli", "command": "/Users/moi/.local/bin/claude"}
"classify": {"engine": "codex-cli", "command": "C:\\Users\\moi\\AppData\\Roaming\\npm\\codex.cmd", "model": "<petit modèle>"}
"classify": {"engine": "gemini-cli", "command": "/Users/moi/.local/bin/agy", "model": "<modèle Flash de agy models>"}
"classify": {"engine": "ollama", "command": "/usr/local/bin/ollama", "model": "qwen3.5:4b", "reasoning": "off"}
"classify": {"engine": "command", "command": ["llm", "-m", "{model}"], "model": "<modèle>"}
```

Indique de préférence le **chemin complet** de la commande : `which claude` sous macOS et Linux, `where codex` sous Windows. La synchronisation automatique ne connaît pas toujours le `PATH` de ton terminal.

La commande doit fonctionner seule avant d'être branchée. Vérifie avec `claude -p "bonjour"`, `codex exec "bonjour"`, `agy -p "bonjour"` ou `ollama run qwen3.5:4b "bonjour"`. Si elle demande une connexion, fais `claude auth login` ou `codex login` toi-même, ou ouvre `agy` une fois.

## Résumés et notes

Les résumés d'annonces (`summaries`) et les énigmes des notes mystère (`notes.mystery`, édition `main`) reprennent l'IA, le modèle et le raisonnement du rangement, sauf réglage contraire. Pour les couper : `"summaries": {"enabled": false}`.

## Confidentialité et coût

- **Avec une IA locale, rien ne sort de ton ordinateur** : le pont ne parle qu'à l'adresse 127.0.0.1.
- **Envoyé à l'IA** :
  - noms des fichiers, des sections et des activités ;
  - arborescence du dossier du cours ;
  - quelques fichiers déjà rangés en exemple ;
  - tes règles de rangement ;
  - pour les résumés, le texte de l'annonce.
- **Jamais envoyé** : le contenu des documents, ton jeton, tes notes (sauf la note elle-même au modèle de l'énigme mystère, si les notes sont activées).
- Chaque appel d'une ligne de commande se fait dans un **dossier temporaire vide**, sans outils quand la commande le permet. Claude Code est lancé sans outils, sans skills ni serveurs MCP ; Codex dans un bac à sable en lecture seule ; Antigravity dans son bac à sable, sans terminal pour accepter une écriture ou une commande. L'IA ne peut donc ni lire ni modifier tes fichiers. Avec Antigravity, chaque appel reste dans son historique de conversations.
- **Coût** : aucun avec une IA locale. Un passage sans nouveauté n'appelle aucune IA. Chaque annonce n'est résumée qu'une fois. Compte un appel par lot de nouveaux fichiers ambigus d'un cours.
- Le texte des annonces est traité comme une **donnée** : la consigne interdit à l'IA d'obéir à une instruction qu'il contiendrait.

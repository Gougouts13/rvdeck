# Créer un plugin RV Deck

Un plugin est un dossier qui contient un fichier `plugin.json` et un ou plusieurs scripts ou programmes.
Compresse ce dossier en `.zip`, puis charge-le avec **Plugins > Charger un plugin…**

## plugin.json

```json
{
  "id": "mon-plugin",
  "name": "Mon plugin",
  "actions": [
    {
      "id": "bonjour",
      "name": "Dire bonjour",
      "icon": "E8BD",
      "run": "bonjour.ps1",
      "args": ["{prenom}"],
      "fields": [
        { "id": "prenom", "label": "Prénom", "default": "Alex" },
        { "id": "ton", "label": "Ton", "default": "Calme", "options": ["Calme", "Joyeux"] }
      ]
    }
  ]
}
```

- `id` du plugin : minuscules, chiffres et tirets.
- `icon` : code d'un symbole de la police « Segoe MDL2 Assets » (facultatif).
- `run` : le fichier à lancer, dans le dossier du plugin. Types acceptés : `.exe`, `.ps1`, `.py`, `.js`.
  Python ou Node.js doivent être installés pour `.py` et `.js`.
- `fields` : les réglages affichés dans l'éditeur. Avec `options`, l'utilisateur choisit dans une liste.
- `args` : les paramètres envoyés au programme. `{prenom}` est remplacé par la valeur du champ.
  Chaque champ est aussi disponible dans une variable, par exemple `RVDECK_PRENOM`.

## bonjour.ps1

```powershell
param([string]$Prenom)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
"Bonjour $Prenom !"
```

- La dernière ligne affichée par le programme apparaît en bas de RV Deck.
- Pour signaler une erreur, écris-la dans la sortie d'erreur et termine avec un code différent de 0.
- Dans un scénario, l'étape suivante attend la fin du plugin.
- Enregistre les scripts `.ps1` en « UTF-8 avec BOM » pour que les accents s'affichent bien.

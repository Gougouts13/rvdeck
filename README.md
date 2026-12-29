# RV Deck

Un deck de 15 boutons pour Windows, dans l'esprit d'un Stream Deck, sans matériel.

- Ouvrir un site, un programme, un fichier ou un dossier ; fermer une application
- Raccourcis clavier, texte, souris, volume, musique, luminosité
- Scénarios : plusieurs étapes derrière une seule touche, avec marche arrière
- Une note sur chaque action et chaque étape, pour se rappeler à quoi elle sert
- Position de la souris enregistrée avec F8, Ctrl + Maj ou un bouton (RV Deck se replie 4 secondes)
- Liste d'actions à classer soi-même : ordre, A à Z, catégories
- Deuxième et troisième actions avec un double-clic ou un triple-clic
- Boutons affichés sur un téléphone ou une tablette Android branché en USB
- Programmes et sites ouverts en plein écran (réglable pour chaque bouton)
- Images animées (`.gif`) sur les boutons
- Export et import d'un seul bouton (`.rvbouton`)
- Pages, dossiers de boutons et profils, avec export et import
- Icônes personnelles, police, taille et couleurs
- Mode mini et plein écran
- Plugins RV Deck, et prise en charge partielle des plugins Stream Deck

## Installer

1. Installer [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Télécharger `RVDeck.exe` dans la [dernière version](https://github.com/Gougouts13/rvdeck/releases/latest).
3. Le mettre dans un dossier à lui, par exemple `Documents\RV Deck`, puis le lancer.

Les réglages sont gardés dans le dossier `data`, à côté du programme.

## Mises à jour

RV Deck regarde une fois par jour, au démarrage, s'il y a une nouvelle version. On peut aussi cliquer sur
ⓘ (À propos), puis « Rechercher une mise à jour ». Il se remplace et redémarre en gardant les réglages.

## Publier une nouvelle version

Envoyer les fichiers modifiés et augmenter `<Version>` dans `RVDeck.csproj` : GitHub compile et publie tout seul.

## Compiler

    dotnet publish RVDeck.csproj -c Release -o out

Créé par Herve.g. RV Deck n'est pas lié à Elgato ; « Stream Deck » est une marque de son propriétaire.

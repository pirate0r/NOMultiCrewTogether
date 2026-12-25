# NOMultiCrewTogether source

The code of the mod, as built for version 0.27.1.

To build it you need the .NET SDK and a copy of Nuclear Option with BepInEx 5 installed. Point `GameDir` at the game's folder:

```
dotnet build NOMultiCrewTogether.csproj -c Release -p:GameDir="C:\path\to\Nuclear Option"
```

The game's own files are only referenced from that folder. None of them are included here.

`tests` checks the crew rules without the game: `dotnet run --project tests/tests.csproj`.

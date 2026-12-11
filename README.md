# Trash cleaner

Trash cleaner porządkuje wybrane foldery tymczasowe, pamięci podręczne i własne katalogi w Windows. Aplikacja i dodatek NVDA korzystają z tego samego silnika czyszczenia i mają polski interfejs.

## Którą wersję wybrać?

| Funkcja | Aplikacja Windows | Dodatek NVDA |
| --- | --- | --- |
| Uruchomienie | Osobne okno z raportem po uruchomieniu programu | Skróty dostępne podczas pracy NVDA |
| Czyszczenie ręczne | Przycisk **Usuń zawartość…** i potwierdzenie | **NVDA+Delete** otwiera raport z pytaniem. **NVDA+Shift+Delete** czyści od razu i odczytuje podsumowanie |
| Harmonogram | — | Opcjonalnie przy starcie NVDA lub w wybranych odstępach czasu. Domyślnie **Nigdy** |
| Ustawienia | Jedna lista miejsc i jeden próg wieku | Osobne zaznaczenia i progi wieku dla skrótów i automatu |
| Wymagania dla gotowego wydania | Windows x64 i .NET Desktop Runtime 10 x64 | Windows x64, NVDA 2026.1 lub nowsze i .NET Runtime 10 x64 |

## Pobranie i instalacja

Obie paczki są w [wydaniach GitHub](https://github.com/Pates2004/trash-cleaner/releases).

- **Aplikacja Windows.** Rozpakuj `trash-cleaner-windows-x64.zip` i uruchom `Trash cleaner.exe`. Zachowaj wszystkie rozpakowane pliki w jednym folderze.
- **Dodatek NVDA.** Otwórz `trashCleaner-<wersja>.nvda-addon`, potwierdź instalację i uruchom ponownie NVDA. Ustawienia znajdziesz w kategorii **Trash cleaner**. Skróty możesz zmienić w **Zdarzeniach wejścia**. Obsługę kalendarza i raportu opisuje [pomoc dodatku](NvdaAddon/addon/doc/pl/readme.html).

## Miejsca i reguły czyszczenia

- **`work\Trash` na dostępnych dyskach.** Czyści zawartość bezpośrednich podfolderów. Przykładowo usuwa `D:\work\Trash\mama\stary.txt`, zachowując `D:\work\Trash\mama` oraz pliki leżące bezpośrednio w `D:\work\Trash`.
- **Temp i pamięci podręczne.** Lista zawiera między innymi Temp użytkownika i Windows, `TempState` aplikacji ze Sklepu Microsoft, pobrane pakiety Windows Update oraz rozpoznane pamięci Unigrama, Kodeksika, Firefoksa, Chrome, Edge, Steam, Discorda i NuGet. Minimalny wiek elementów wynosi domyślnie 7 dni. Dostępny jest wybór **Bez progu wieku**. Aktywne aplikacje lub usługi mogą wstrzymać część czyszczenia.
- **Własne foldery.** W ustawieniach wybierz **Dodaj folder…**. **Cała zawartość** obejmuje pliki i wszystkie podfoldery w środku. **Tylko zawartość podfolderów** działa tak jak opcja `work\Trash`. Oba tryby zachowują sam wybrany folder. Własne foldery i `work\Trash` są czyszczone bez progu wieku.

Na liście użyj strzałek i spacji, aby zmienić zaznaczenie. Delete usuwa wskazaną pozycję z ustawień. **Usuń wszystkie** opróżnia listę, a **Przywróć fabryczne** zastępuje ją zaznaczonymi pozycjami fabrycznymi. W NVDA obie listy dzielą pozycje, a ich zaznaczenia są niezależne. Nowy własny folder jest zaznaczony dla skrótów.

Czyszczenie usuwa dane trwale. Silnik pomija dowiązania i inne punkty ponownej analizy. Podsumowanie podaje łączne liczby i rozmiar, a pole szczegółów zawiera rozbicie na lokalizacje i uwagi.

## Kompilacja ze źródeł

Użyj Windows x64 i .NET SDK 10. Do spakowania dodatku potrzebny jest również Python 3. Uruchom w PowerShellu z katalogu repozytorium.

```powershell
$buildDir = Join-Path $env:TEMP 'TrashCleanerBuild'
dotnet build .\TrashCleaner.csproj -c Release -o .\Installfiles --artifacts-path (Join-Path $buildDir 'Desktop') -p:DebugType=none
python .\NvdaAddon\build.py (Join-Path $buildDir 'NvdaAddon')
```

Wyniki znajdziesz w `Installfiles`. Projekt Windows Forms znajduje się w katalogu głównym. `NvdaAddon` zawiera interfejs dodatku, harmonogram, skrypt pakujący i projekt procesu pomocniczego. Proces pomocniczy kompiluje te same źródła odpowiedzialne za skanowanie, czyszczenie i raporty.

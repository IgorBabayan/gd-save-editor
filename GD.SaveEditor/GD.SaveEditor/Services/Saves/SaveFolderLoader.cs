using System.IO;
using GD.SaveEditor.Services.Saves.Models;

namespace GD.SaveEditor.Services.Saves;

public sealed class SaveFolderLoader(ISaveFolderScanner scanner, ICharacterSaveParser parser) : ISaveFolderLoader
{
    /// <summary>
    /// Reads every character file of the folder. The files are decrypted side by side (each one is independent and the
    /// decryption is CPU bound); characters and errors keep the order of the scanned files.
    /// </summary>
    public Task<SaveFolderContent> LoadAsync(string saveFolder, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var files = scanner.FindCharacterFiles(saveFolder);
            var results = new (CharacterSave? Character, SaveFileError? Error)[files.Count];

            Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var file = files[i];
                try
                {
                    results[i] = (parser.Parse(file), null);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    results[i] = (null, new SaveFileError(file, ex.Message));
                }
            });

            var characters = new List<CharacterSave>(files.Count);
            var errors = new List<SaveFileError>();
            foreach (var (character, error) in results)
            {
                if (character is not null)
                    characters.Add(character);
                else if (error is not null)
                    errors.Add(error);
            }

            return new SaveFolderContent(characters, errors);
        }, cancellationToken);

    public Task<CharacterSave> LoadCharacterAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.Run(() => parser.Parse(filePath), cancellationToken);
}

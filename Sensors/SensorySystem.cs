using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Reflexes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ISIDA.Sensors
{
  /// <summary>
  /// Представляет систему сенсорного восприятия симбионта
  /// </summary>
  public sealed class SensorySystem : IDisposable
  {
    #region Поля и свойства

    private GeneticReflexesSystem _geneticReflexesSystem;
    private PerceptionImagesSystem _perceptionImagesSystem;
    private readonly GomeostasSystem _gomeostas;
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;

    private static SensorySystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы сенсорного восприятия
    /// </summary>
    /// <exception cref="InvalidOperationException">Выбрасывается если система не инициализирована</exception>
    public static SensorySystem Instance => _instance ??
        throw new InvalidOperationException("SensorySystem не инициализирован");

    /// <summary>
    /// Признак инициализации системы
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Имя файла с первичными символами по умолчанию
    /// </summary>
    public const string DefaultVerbalPrimariesFileName = "DefaultVerbalPrimaries";

    /// <summary>
    /// Имя файла с первичными командами по умолчанию
    /// </summary>
    public const string DefaultCommandPrimariesFileName = "DefaultCommandPrimaries";

    /// <summary>
    /// Имя файла с первичными токенами Cad-канала по умолчанию (CAD-операции)
    /// </summary>
    public const string DefaultCadPrimariesFileName = "DefaultCadPrimaries";

    /// <summary>
    /// Имя директории вербального канала
    /// </summary>
    public const string VerbalChannelFolder = "";

    private readonly string _sensorsFolderPath;

    /// <summary>
    /// Устанавливает или получает авторитарный режим вербального канала
    /// (делегирует вызов VerbalChannel с его собственной блокировкой)
    /// </summary>
    public bool VerbalAuthoritativeMode
    {
      get => VerbalChannel?.AuthoritativeMode ?? false;
      set
      {
        if (VerbalChannel != null)
        {
          VerbalChannel.AuthoritativeMode = value;
        }
      }
    }

    /// <summary>
    /// Устанавливает или получает порог подтверждения для вербального канала
    /// (делегирует вызов VerbalChannel с его собственной блокировкой)
    /// </summary>
    public int VerbalRecognitionThreshold
    {
      get => VerbalChannel?.RecognitionThreshold ?? 0;
      set
      {
        if (VerbalChannel != null)
        {
          VerbalChannel.RecognitionThreshold = value;
        }
      }
    }

    /// <summary>
    /// Вербальный сенсорный канал
    /// </summary>
    public VerbalSensorChannel VerbalChannel { get; private set; }

    /// <summary>
    /// Командный сенсорный канал: атомарные токены команд из внешней среды хоста
    /// (редактор, таблица, САПР и т. п. — по данным интеграции, не только вербальная речь).
    /// </summary>
    public VerbalSensorChannel CommandChannel { get; private set; }

    /// <summary>
    /// Устанавливает или получает авторитарный режим командного канала
    /// </summary>
    public bool CommandAuthoritativeMode
    {
      get => CommandChannel?.AuthoritativeMode ?? false;
      set
      {
        if (CommandChannel != null)
          CommandChannel.AuthoritativeMode = value;
      }
    }

    /// <summary>
    /// Устанавливает или получает порог подтверждения для командного канала
    /// </summary>
    public int CommandRecognitionThreshold
    {
      get => CommandChannel?.RecognitionThreshold ?? 0;
      set
      {
        if (CommandChannel != null)
          CommandChannel.RecognitionThreshold = value;
      }
    }

    /// <summary>
    /// Cad-канал: атомарные токены операций CAD (CadOpWords.dat / CadOpPhrases.dat и первичники).
    /// </summary>
    public VerbalSensorChannel CadOpsChannel { get; private set; }

    /// <summary>
    /// Устанавливает или получает авторитарный режим Cad-канала
    /// </summary>
    public bool CadOpsAuthoritativeMode
    {
      get => CadOpsChannel?.AuthoritativeMode ?? false;
      set
      {
        if (CadOpsChannel != null)
          CadOpsChannel.AuthoritativeMode = value;
      }
    }

    /// <summary>
    /// Устанавливает или получает порог подтверждения для Cad-канала
    /// </summary>
    public int CadOpsRecognitionThreshold
    {
      get => CadOpsChannel?.RecognitionThreshold ?? 0;
      set
      {
        if (CadOpsChannel != null)
          CadOpsChannel.RecognitionThreshold = value;
      }
    }

    #endregion

    #region Инициализация

    /// <summary>
    /// Устанавливает системы для каскадной очистки (вторичная инициализация)
    /// </summary>
    public void SetDependentSystems(GeneticReflexesSystem geneticReflexesSystem, PerceptionImagesSystem perceptionImagesSystem)
    {
      _lock.EnterWriteLock();
      try
      {
        UnsubscribeFromEvents();

        _geneticReflexesSystem = geneticReflexesSystem;
        _perceptionImagesSystem = perceptionImagesSystem;

        SubscribeToEvents();
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Инициализирует глобальный экземпляр системы
    /// </summary>
    /// <param name="gomeostasSystem">Ссылка на класс гомеостаза</param>
    /// <param name="dataFolderPath">Путь к корню каталога <c>Data</c> (если null — используется путь по умолчанию)</param>
    /// <exception cref="InvalidOperationException">Выбрасывается если система уже инициализирована</exception>
    public static void InitializeInstance(
        GomeostasSystem gomeostasSystem,
        string dataFolderPath = null)
    {
      if (_instance != null)
        throw new InvalidOperationException("SensorySystem уже инициализирован");

      _instance = new SensorySystem(gomeostasSystem, dataFolderPath);
    }

    /// <summary>Имя подкаталога данных сенсоров внутри <c>Data</c>.</summary>
    public const string SensorsSubfolder = IsidaDataPaths.SensorsSubfolder;

    private SensorySystem(
      GomeostasSystem gomeostasSystem,
      string dataFolderPath)
    {
      _sensorsFolderPath = IsidaDataPaths.ResolveSensorsFolder(dataFolderPath);

      _gomeostas = gomeostasSystem ?? throw new ArgumentNullException(nameof(gomeostasSystem));

      SubscribeToEvents();
      try
      {
        EnsureDataDirectory();

        // Загружаем первичные сенсоры и инициализируем вербальный канал
        var primarySensorsPath = Path.Combine(_sensorsFolderPath,
            $"{DefaultVerbalPrimariesFileName}.tmp");

        VerbalChannel = new VerbalSensorChannel(
            _gomeostas,
            _sensorsFolderPath,
            primarySensorsPath);

        var commandPrimariesPath = Path.Combine(_sensorsFolderPath,
            $"{DefaultCommandPrimariesFileName}.tmp");

        CommandChannel = new VerbalSensorChannel(
            _gomeostas,
            _sensorsFolderPath,
            commandPrimariesPath,
            SensorChannelOptions.Command);

        // Cad-канал: атомарные токены операций CAD. Файл первичников создаётся со стартовым
        // словарём, если отсутствует (иначе AtomicTokens-канал молча ничего не воспринимает).
        var cadPrimariesPath = Path.Combine(_sensorsFolderPath,
            $"{DefaultCadPrimariesFileName}.tmp");
        EnsureCadPrimariesFile(cadPrimariesPath);

        CadOpsChannel = new VerbalSensorChannel(
            _gomeostas,
            _sensorsFolderPath,
            cadPrimariesPath,
            SensorChannelOptions.CadOps);

        SubscribeToEvents();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    private void EnsureDataDirectory()
    {
      if (!Directory.Exists(_sensorsFolderPath))
        Directory.CreateDirectory(_sensorsFolderPath);
    }

    /// <summary>
    /// Стартовый словарь токенов CadOps (контракт с Velum, см. ТЗ §2.2/§3.4).
    /// Токены ограничены символами [a-z.] и не содержат '|' (разделитель формата .dat).
    /// </summary>
    private static readonly string[] CadOpsPrimaryTokens =
    {
      "cad.sketch.create",
      "cad.feature.extrude",
      "cad.feature.cut",
      "cad.feature.fillet",
      "cad.feature.chamfer",
      "cad.plane.front",
      "cad.plane.top",
      "cad.plane.right",
      "cad.dir.normal",
      "cad.dir.opposite"
    };

    /// <summary>
    /// Создаёт файл первичников Cad-канала со стартовым словарём токенов, если он отсутствует,
    /// и дописывает в существующий файл токены, которых в нём ещё нет.
    /// Формат строки: <c>токен|#|ID</c> (ID — порядковый номер в словаре, начиная с 1).
    /// </summary>
    /// <remarks>
    /// Дописывание обязательно: <c>VerbalSensorChannel.ResolvePrimaryIds</c> молча пропускает
    /// токен, которого нет в словаре первичников, — новый токен операции (например
    /// <c>cad.feature.fillet</c>) никогда не попал бы в дерево на уже развёрнутых машинах.
    /// </remarks>
    /// <param name="filePath">Полный путь к файлу первичников.</param>
    private static void EnsureCadPrimariesFile(string filePath)
    {
      var directory = Path.GetDirectoryName(filePath);
      if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        Directory.CreateDirectory(directory);

      if (!File.Exists(filePath))
      {
        var newLines = new List<string>(CadOpsPrimaryTokens.Length + 1)
        {
          "# Формат: Токен|#|ID (атомарные первичники CadOps)"
        };
        for (int i = 0; i < CadOpsPrimaryTokens.Length; i++)
          newLines.Add($"{CadOpsPrimaryTokens[i]}|#|{i + 1}");

        File.WriteAllLines(filePath, newLines);
        return;
      }

      var known = new HashSet<string>(StringComparer.Ordinal);
      int maxId = 0;
      foreach (string line in File.ReadAllLines(filePath))
      {
        string text = (line ?? string.Empty).Trim();
        if (text.Length == 0 || text.StartsWith("#", StringComparison.Ordinal))
          continue;

        string[] parts = text.Split('|');
        if (parts.Length < 2)
          continue;

        string token = parts[0].Trim();
        if (token.Length == 0)
          continue;

        known.Add(token);

        int id;
        if (int.TryParse(parts[1].Trim(), out id) && id > maxId)
          maxId = id;
      }

      var missing = new List<string>();
      foreach (string token in CadOpsPrimaryTokens)
      {
        if (known.Contains(token))
          continue;

        missing.Add($"{token}|#|{++maxId}");
      }

      if (missing.Count == 0)
        return;

      try
      {
        File.AppendAllLines(filePath, missing);
      }
      catch (IOException)
      {
        // Файл занят другим процессом — словарь останется прежним, токен будет пропущен.
      }
    }

    private void SubscribeToEvents()
    {
      if (VerbalChannel != null)
        VerbalChannel.AllPhrasesCleared += OnVerbalPhrasesCleared;
      if (CommandChannel != null)
        CommandChannel.AllPhrasesCleared += OnCommandPhrasesCleared;
      if (CadOpsChannel != null)
        CadOpsChannel.AllPhrasesCleared += OnCadOpsPhrasesCleared;
    }

    private void UnsubscribeFromEvents()
    {
      if (VerbalChannel != null)
        VerbalChannel.AllPhrasesCleared -= OnVerbalPhrasesCleared;
      if (CommandChannel != null)
        CommandChannel.AllPhrasesCleared -= OnCommandPhrasesCleared;
      if (CadOpsChannel != null)
        CadOpsChannel.AllPhrasesCleared -= OnCadOpsPhrasesCleared;
    }

    /// <summary>
    /// Очистка вербального канала: стирает образы стимула (PhraseIdList) всех каналов.
    /// Отдельный обработчик на канал — очистка одного канала не задевает образы других (§2.3).
    /// </summary>
    private void OnVerbalPhrasesCleared()
    {
      try
      {
        _perceptionImagesSystem?.ClearAllPhraseIds();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    /// <summary>
    /// Очистка командного канала: стирает списки паттернов команды (CommandPatternIdList).
    /// </summary>
    private void OnCommandPhrasesCleared()
    {
      try
      {
        _perceptionImagesSystem?.ClearAllCommandPatternIds();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    /// <summary>
    /// Очистка Cad-канала: удаляет образы восприятия канала ChannelId=CadOps (channel-scoped,
    /// ТЗ CadOps R6/R3). Образы других каналов не затрагиваются.
    /// </summary>
    private void OnCadOpsPhrasesCleared()
    {
      // С ревизии 6.5 (R6/R3) CAD-образы — отдельный канал (ChannelId=CadOps): очистка
      // CadOps-канала удаляет образы этого канала (channel-scoped cleanup). Образы других
      // каналов не затрагиваются.
      try
      {
        _perceptionImagesSystem?.RemoveImagesByChannel(PerceptionImagesSystem.PerceptionChannel.CadOps);
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    #endregion

    #region Освобождение ресурсов

    /// <summary>
    /// Освобождает ресурсы системы
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        UnsubscribeFromEvents();
        VerbalChannel?.Dispose();
        CommandChannel?.Dispose();
        CadOpsChannel?.Dispose();
      }
      finally
      {
        _lock?.Dispose();
        _disposed = true;
        _instance = null;
      }
    }

    #endregion

  }
}
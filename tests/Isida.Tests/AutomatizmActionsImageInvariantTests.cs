using System;
using System.IO;
using System.Reflection;
using ISIDA.Common;
using ISIDA.Psychic.Automatism;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Регрессионные тесты инварианта «нет образа действий — нет автоматизма».
  /// <para>
  /// Корень бага: <c>ActionsImagesSystem.LoadActionsImages</c> звал <c>CreateActionsImageCore</c>
  /// с <c>allowEmptyLists: false</c>, поэтому образ рецепта CAD-сессии/звена (у него намеренно
  /// пусты <c>ActIdList</c>/<c>PhraseIdList</c>/<c>CommandPatternIdList</c>, всё живёт в <c>Params</c>)
  /// молча выбрасывался при загрузке. Образ записывался на диск, но после перезапуска исчезал,
  /// а <c>automatizm.dat</c> продолжал ссылаться на его ID — автоматизм оставался с висячей ссылкой
  /// и не запускался (<c>GetActionsImage(...)</c> → null).
  /// </para>
  /// <para>
  /// Проверяется: (1) образ с пустыми списками и непустым <c>Params</c> переживает загрузку из файла;
  /// (2) создание автоматизма с отсутствующим образом отклоняется, когда реестр образов подключён;
  /// (3) автоматизм с висячей ссылкой, переживший загрузку <c>automatizm.dat</c>, отбрасывается
  /// при подключении реестра образов.
  /// </para>
  /// <remarks>
  /// Тесты работают на приватных экземплярах систем (рефлексия по приватному конструктору),
  /// чтобы не менять глобальное состояние других тестов коллекции.
  /// </remarks>
  [Collection("EngineIntegration")]
  public sealed class AutomatizmActionsImageInvariantTests : EngineIntegrationTestBase
  {
    public AutomatizmActionsImageInvariantTests(EngineFixture engine) : base(engine)
    {
      if (!ActionsImagesSystem.IsInitialized)
        ActionsImagesSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmTreeSystem.IsInitialized)
        AutomatizmTreeSystem.InitializeInstance(Engine.DataDir);
      if (!AutomatizmSystem.IsInitialized)
        AutomatizmSystem.InitializeInstance(Engine.DataDir);
    }

    private static ActionsImagesSystem ActionImages => ActionsImagesSystem.Instance;

    /// <summary>ID образа действий, которого заведомо нет в системе.</summary>
    private const int MissingActionsImageId = 999999;

    /// <summary>Создаёт экземпляр системы через приватный конструктор (для тестов загрузки из файла).</summary>
    private static T ConstructPrivateInstance<T>(string dataFolder) where T : class
    {
      var ctor = typeof(T).GetConstructor(
          BindingFlags.NonPublic | BindingFlags.Instance,
          binder: null,
          new[] { typeof(string) },
          modifiers: null);

      Assert.NotNull(ctor);
      return (T)ctor.Invoke(new object[] { dataFolder });
    }

    /// <summary>Подключает реестр образов действий к экземпляру системы автоматизмов.</summary>
    private static void ConnectActionsImagesRegistry(AutomatizmSystem system, ActionsImagesSystem registry)
    {
      typeof(AutomatizmSystem)
          .GetMethod("SetActionsImagesSystem", BindingFlags.NonPublic | BindingFlags.Instance)
          .Invoke(system, new object[] { registry });
    }

    private static string ActionsImagesFilePath(string dataFolder)
    {
      return Path.Combine(
          IsidaDataPaths.ResolvePsychicSubmoduleFolder(dataFolder, "Automatism"),
          "action_images.dat");
    }

    private static string AutomatizmFilePath(string dataFolder)
    {
      return Path.Combine(
          IsidaDataPaths.ResolvePsychicSubmoduleFolder(dataFolder, "Automatism"),
          "automatizm.dat");
    }

    #region Образ рецепта переживает загрузку из файла

    [Fact]
    public void LoadActionsImages_RecipeImageWithEmptyLists_IsRestored()
    {
      string dataFolder = Path.Combine(Path.GetTempPath(), "isida_test_ai_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dataFolder);
      try
      {
        // Первый экземпляр создаёт файл с шапкой (штатный путь при отсутствии файла).
        ConstructPrivateInstance<ActionsImagesSystem>(dataFolder);
        string filePath = ActionsImagesFilePath(dataFolder);
        Assert.True(File.Exists(filePath), "файл action_images.dat не создан");

        // Образ звена CadOps: списки пусты, всё живёт в Params (как у CreateDeltaRecipeImage).
        File.AppendAllText(filePath, "77|||0|0|0|0||seq_from=1;seq_to=2;session_id=s_regress;token_sequence=cad.sketch.create" + Environment.NewLine);

        // Второй экземпляр = «перезапуск движка»: образ обязан восстановиться.
        var reloaded = ConstructPrivateInstance<ActionsImagesSystem>(dataFolder);
        var image = reloaded.GetActionsImage(77);

        Assert.NotNull(image);
        Assert.Empty(image.ActIdList);
        Assert.Empty(image.PhraseIdList);
        Assert.Empty(image.CommandPatternIdList);
        Assert.Equal("s_regress", image.Params["session_id"]);
      }
      finally
      {
        if (Directory.Exists(dataFolder))
          Directory.Delete(dataFolder, recursive: true);
      }
    }

    #endregion

    #region Автоматизм без образа не создаётся

    [Fact]
    public void CreateNewAutomatizm_MissingActionsImage_WhenRegistryConnected_IsRefused()
    {
      string dataFolder = Path.Combine(Path.GetTempPath(), "isida_test_au_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dataFolder);

      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 3;
      try
      {
        var system = ConstructPrivateInstance<AutomatizmSystem>(dataFolder);
        Assert.Null(ActionImages.GetActionsImage(MissingActionsImageId));
        ConnectActionsImagesRegistry(system, ActionImages);

        var (id, atmz) = system.CreateNewAutomatizm(33, MissingActionsImageId, checkUnicum: false);

        Assert.Equal(0, id);
        Assert.Null(atmz);
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
        if (Directory.Exists(dataFolder))
          Directory.Delete(dataFolder, recursive: true);
      }
    }

    [Fact]
    public void CreateNewAutomatizm_ExistingActionsImage_WhenRegistryConnected_IsCreated()
    {
      string dataFolder = Path.Combine(Path.GetTempPath(), "isida_test_au_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dataFolder);

      // Образ звена CadOps: списки пусты, значит безRound-trip-фикса он бы не пережил загрузку.
      var (imageId, image) = ActionImages.CreateDeltaRecipeImage(
          "s_inv_" + Engine.NextSeed(), "cad.sketch.create", "mass=1", seqFrom: 1, seqTo: 1, checkUnicum: true);
      Assert.True(imageId > 0);
      Assert.NotNull(image);

      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 3;
      try
      {
        var system = ConstructPrivateInstance<AutomatizmSystem>(dataFolder);
        ConnectActionsImagesRegistry(system, ActionImages);

        var (id, atmz) = system.CreateNewAutomatizm(33, imageId, checkUnicum: false);

        Assert.True(id > 0, "автоматизм с существующим образом не создан");
        Assert.NotNull(atmz);
        Assert.Equal(imageId, atmz.ActionsImageID);
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
        if (Directory.Exists(dataFolder))
          Directory.Delete(dataFolder, recursive: true);
      }
    }

    #endregion

    #region Висячая ссылка не переживает перезапуск

    [Fact]
    public void LoadAutomatizm_DanglingActionsImageReference_IsDroppedOnRegistryConnect()
    {
      string dataFolder = Path.Combine(Path.GetTempPath(), "isida_test_au_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dataFolder);

      int stage = AppGlobalState.EvolutionStage;
      AppGlobalState.EvolutionStage = 3;
      try
      {
        // Первый экземпляр создаёт файл с шапкой; затем дописываем автоматизм,
        // ссылающийся на образ 55, которого в реестре нет.
        ConstructPrivateInstance<AutomatizmSystem>(dataFolder);
        string filePath = AutomatizmFilePath(dataFolder);
        Assert.True(File.Exists(filePath), "файл automatizm.dat не создан");

        // ID при загрузке перенумеровываются последовательно, поэтому строка идёт первой (ID=1).
        File.AppendAllText(filePath, "1|33|1|55|0|5|0|0|" + Environment.NewLine);

        var reloaded = ConstructPrivateInstance<AutomatizmSystem>(dataFolder);
        var loaded = reloaded.GetAllAutomatizms();
        Assert.Single(loaded);
        Assert.Equal(55, loaded[0].ActionsImageID);

        // Подключение реестра образов обязано отбросить автоматизм с висячей ссылкой.
        ConnectActionsImagesRegistry(reloaded, ActionImages);

        Assert.Empty(reloaded.GetAllAutomatizms());
      }
      finally
      {
        AppGlobalState.EvolutionStage = stage;
        if (Directory.Exists(dataFolder))
          Directory.Delete(dataFolder, recursive: true);
      }
    }

    #endregion
  }
}
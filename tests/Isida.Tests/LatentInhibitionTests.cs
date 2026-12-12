using System.IO;
using System.Linq;
using ISIDA.Common;
using ISIDA.Reflexes;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Латентное торможение (LI, Lubov–Moore) как долговременный анти-мусорный фильтр.
  /// <para>
  /// Базовый механизм «CS без US учится медленнее» покрыт в
  /// <see cref="CompetitiveLearningTests.LatentInhibition_UnreinforcedCsLearnsSlowerThanControl"/>.
  /// Здесь — доработки по уточнённому ТЗ: контекстный ключ накопителя, персист счётчика между
  /// сессиями (файл <c>LatentInhibition.dat</c>), пассивный распад «шума» и учёт нейтральных
  /// стимулов командного канала (вариант «командный мусор»).
  /// </para>
  /// </summary>
  public class LatentInhibitionTests : EngineIntegrationTestBase
  {
    public LatentInhibitionTests(EngineFixture engine) : base(engine) { }

    /// <summary>Раздельное испытание: один CS, затем US в окне τ.</summary>
    private void FeedPair(int cs, int us, int pulse, int baseState = 0, int styleImageId = 0)
    {
      Formation.RecordStimulus(pulse, cs, baseState, styleImageId);
      Formation.RecordStimulus(pulse + 1, 0, 0, 0, us);
      Formation.CheckTemporalCorrelations(pulse + 1);
    }

    private float StrengthOf(int level3) =>
        Crs.GetAllConditionedReflexes().First(r => r.Level3 == level3).AssociationStrength;

    /// <summary>
    /// Пролёт окна τ без US: предъявляем CS и «прокручиваем» время так, чтобы pending-CS
    /// закрылся (латентное торможение накапливается) — в заданном контексте.
    /// </summary>
    private void PresentationWindow(int cs, ref int pulse, int baseState = 0, int styleImageId = 0)
    {
      Formation.RecordStimulus(pulse, cs, baseState, styleImageId);
      Formation.ProcessPendingExtinction(pulse + Settings.TimeWindowPulses + 1);
      pulse += Settings.TimeWindowPulses + 2;
    }

    private string LatentFilePath() =>
        Path.Combine(
            Path.GetDirectoryName(GeneticReflexesSystem.Instance.GetGeneticReflexesFilePath()),
            "LatentInhibition.dat");

    [Fact]
    public void LatentInhibition_IsContextual_OtherLevel1ContextDoesNotReset()
    {
      // Контекст (Level1) входит в ключ накопителя: CS, «зашумлённый» в контексте -1,
      // должен обучаться медленнее в -1, но НЕ получить латентное торможение в контексте 0
      // (в другом контексте это другой стимул). Контрольный CS — чистый в обоих.
      ActivateSeedStyle();
      Settings.LatentInhibitionStrength = 0.9f;
      Settings.LatentInhibitionMinFactor = 0.2f;
      int us = Engine.SeedGeneticReflexId;
      int noisy = NewPhraseImage();
      int control = NewPhraseImage();

      // «Зашумляем» noisy ТОЛЬКО в контексте -1.
      int pulse = 1;
      for (int i = 0; i < 8; i++)
        PresentationWindow(noisy, ref pulse, baseState: -1);

      // Обучаем noisy и control в контексте 0 — торможение noisy в -1 не должно здесь срабатывать.
      for (int i = 0; i < 4; i++)
      {
        FeedPair(noisy, us, 200 + i * 10, baseState: 0);
        FeedPair(control, us, 500 + i * 10, baseState: 0);
      }

      float cNoisy = StrengthOf(noisy);
      float cControl = StrengthOf(control);

      Assert.True(System.Math.Abs(cNoisy - cControl) < 5e-4f,
          $"LI в чужом контексте не должен тормозить обучение в контексте 0: " +
          $"noisy={cNoisy}, control={cControl}");

      // А в СВОЁМ контексте (-1) торможение должно сработать: там накопитель существует,
      // поэтому чистый RW-ряд недостижим.
      for (int i = 0; i < 4; i++)
        FeedPair(noisy, us, 900 + i * 10, baseState: -1);

      var reflexInMinus1 = Crs.GetAllConditionedReflexes()
          .FirstOrDefault(r => r.Level3 == noisy && r.Level1 == -1);
      Assert.NotNull(reflexInMinus1);

      float clean = ExpectedRwStrength(
          Settings.MinAssociationStrength + Settings.InitialStrengthBonus, steps: 3, order: 1);
      Assert.True(reflexInMinus1.AssociationStrength < clean - 1e-3f,
          $"в СВОЁМ контексте (-1) CS обязан быть заторможен: " +
          $"C(-1)={reflexInMinus1.AssociationStrength}, чистый ряд={clean}");
    }

    [Fact]
    public void LatentInhibition_PersistsBetweenSessions_SaveAndReload()
    {
      // Без персиста торможение обнулялось бы при каждом рестарте движка и не имело бы смысла.
      // Накапливаем LI, сохраняем, сбрасываем память (ResetHistory), загружаем — и убеждаемся,
      // что файл действительно пережил цикл и накопитель восстановился.
      ActivateSeedStyle();
      Settings.LatentInhibitionStrength = 0.9f;
      Settings.LatentInhibitionMinFactor = 0.2f;
      int noisy = NewPhraseImage();

      int pulse = 1;
      for (int i = 0; i < 8; i++)
        PresentationWindow(noisy, ref pulse);

      var saveResult = Formation.SaveLatentInhibition();
      Assert.True(saveResult.Success, saveResult.ErrorMessage);
      Assert.True(File.Exists(LatentFilePath()), "файл LatentInhibition.dat обязан появиться");

      // Сбрасываем память и загружаем из файла — накопитель должен восстановиться.
      Formation.ResetHistory();
      Formation.LoadLatentInhibition();

      // Если накопитель восстановился, обучение noisy всё равно будет заторможено.
      int us = Engine.SeedGeneticReflexId;
      int control = NewPhraseImage();
      for (int i = 0; i < 4; i++)
      {
        FeedPair(noisy, us, 200 + i * 10);
        FeedPair(control, us, 500 + i * 10);
      }

      float cNoisy = StrengthOf(noisy);
      float cControl = StrengthOf(control);
      Assert.True(cNoisy < cControl,
          $"после перезагрузки накопитель обязан восстановиться (noisy медленнее): " +
          $"noisy={cNoisy}, control={cControl}");
    }

    [Fact]
    public void LatentInhibition_PassiveDecay_ReducesCounterByHalving()
    {
      // Пассивный распад: раз в LatentInhibitionDecayPeriodPulses пульсов счётчик уменьшается
      // вдвое. Значит после нескольких периодов без новых предъявлений торможение слабеет
      // и стимул начинает учиться быстрее (шум не застревает на полу навсегда).
      ActivateSeedStyle();
      Settings.LatentInhibitionStrength = 0.9f;
      Settings.LatentInhibitionMinFactor = 0.2f;
      Settings.LatentInhibitionDecayPeriodPulses = 5;
      int us = Engine.SeedGeneticReflexId;

      int slowed = NewPhraseImage();
      int baseline = NewPhraseImage();

      // Накапливаем одинаковый LI для slowed.
      int pulse = 1;
      for (int i = 0; i < 8; i++)
        PresentationWindow(slowed, ref pulse);

      // Много «тишины»: прогоняем распад — торможение должно растаять почти в ноль.
      // Время двигаем через движок: UpdateAgentLifetime сам вызывает пассивный распад
      // на кратных LatentInhibitionDecayPeriodPulses пульсах.
      Engine.AdvancePulses(200);

      for (int i = 0; i < 4; i++)
      {
        FeedPair(slowed, us, 1000 + i * 10);
        FeedPair(baseline, us, 1300 + i * 10);
      }

      float cSlowed = StrengthOf(slowed);
      float cBaseline = StrengthOf(baseline);
      Assert.True(System.Math.Abs(cSlowed - cBaseline) < 5e-4f,
          $"после пассивного распада LI должен сойти в ноль, slowed = baseline: " +
          $"slowed={cSlowed}, baseline={cBaseline}");
    }

    [Fact]
    public void LatentInhibition_RegisterNeutralPresentation_AccumulatesWithoutHistory()
    {
      // Вариант «командный мусор»: нейтральный стимул действенного/командного канала
      // (нет реакции в контексте) должен копить LI через RegisterNeutralPresentation,
      // но НЕ создавать записи в истории испытания (не ломать прекондицию/компаунд).
      ActivateSeedStyle();
      Settings.LatentInhibitionStrength = 0.9f;
      Settings.LatentInhibitionMinFactor = 0.2f;
      int us = Engine.SeedGeneticReflexId;
      int noiseCommand = NewPhraseImage();
      int control = NewPhraseImage();

      for (int i = 0; i < 8; i++)
        Formation.RegisterNeutralPresentation(noiseCommand, 0, 0);

      // Реакции по noiseCommand всё ещё нет — нейтральный стимул в текущем контексте.
      Assert.DoesNotContain(Crs.GetAllConditionedReflexes(), r => r.Level3 == noiseCommand);

      for (int i = 0; i < 4; i++)
      {
        FeedPair(noiseCommand, us, 200 + i * 10);
        FeedPair(control, us, 500 + i * 10);
      }

      float cNoise = StrengthOf(noiseCommand);
      float cControl = StrengthOf(control);
      Assert.True(cNoise < cControl,
          $"стимул, накопленный нейтральным каналом, обязан учиться медленнее: " +
          $"noise={cNoise}, control={cControl}");
    }

    [Fact]
    public void LatentInhibition_NeutralPresentationOnActivatedCs_DoesNotAccumulate()
    {
      // Фильтр: если у стимула уже есть условный рефлекс в этом контексте, нейтральные
      // предъявления не должны копиться (иначе активируемый CS сам бы себя хоронил).
      ActivateSeedStyle();
      Settings.LatentInhibitionStrength = 0.9f;
      Settings.LatentInhibitionMinFactor = 0.2f;
      int activated = NewPhraseImage();
      AddReflex(activated, authoritative: true);

      for (int i = 0; i < 8; i++)
        Formation.RegisterNeutralPresentation(activated, 0, 0);

      int us = Engine.SeedGeneticReflexId;
      int control = NewPhraseImage();
      for (int i = 0; i < 3; i++)
      {
        FeedPair(activated, us, 200 + i * 10);
        FeedPair(control, us, 500 + i * 10);
      }

      float cActivated = StrengthOf(activated);
      float cControl = StrengthOf(control);
      Assert.True(cActivated > Settings.ActivationThreshold,
          $"защищённый (обусловленный) CS не должен тормозиться: C={cActivated}");
      Assert.True(cActivated > cControl - 1e-3f,
          $"обусловленный CS обязан учиться не медленнее контроля: activated={cActivated}, control={cControl}");
    }
  }
}

using System;
using System.Collections.Generic;
using ISIDA.Common;
using ISIDA.Psychic;
using ISIDA.Psychic.Automatism;
using Xunit;

namespace Isida.Tests
{
  /// <summary>
  /// Таблица решений арбитража уровня 1 (<see cref="AutomatizmLevel1Arbitration"/>) и
  /// стадийная инерция надёжности (<see cref="AutomatizmConsolidationService"/>).
  /// <para>
  /// Проверяются правила, а не сценарий психики: <c>ProcessLevel1</c> сводится к
  /// «прогноз → вердикт → <see cref="AutomatizmConsolidationService.TryPassivate"/>»,
  /// поэтому обе половины воспроизводятся без движка и без эпизодической памяти.
  /// </para>
  /// </summary>
  public class AutomatizmReliabilityTests
  {
    #region Арбитраж уровня 1

    [Theory]
    [InlineData(0, 0, AutomatizmLevel1Verdict.ExecuteWithoutData)]
    [InlineData(0, -7, AutomatizmLevel1Verdict.ExecuteWithoutData)]
    [InlineData(1, 0, AutomatizmLevel1Verdict.ExecuteWithConfidence)]
    [InlineData(1, 3, AutomatizmLevel1Verdict.ExecuteWithConfidence)]
    [InlineData(1, -1, AutomatizmLevel1Verdict.DeferToLevel2)]
    [InlineData(4, -9, AutomatizmLevel1Verdict.DeferToLevel2)]
    public void Decide_Table_ReturnsExpected(int accuracy, int effect, AutomatizmLevel1Verdict expected)
    {
      Assert.Equal(expected, AutomatizmLevel1Arbitration.Decide(accuracy, effect));
    }

    #endregion

    #region Шаг надёжности

    [Theory]
    [InlineData(2, 5)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    [InlineData(5, 1)]
    [InlineData(1, 1)]
    public void GetReliabilityStep_ByStage(int stage, int expected)
    {
      Assert.Equal(expected, AutomatizmConsolidationService.GetReliabilityStep(stage));
    }

    #endregion

    #region Стартовая полезность

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(4, 0)]
    public void GetInitialUsefulness_DefaultRole_StageDependent(int stage, int expected)
    {
      Assert.Equal(expected,
          AutomatizmConsolidationService.GetInitialUsefulness(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, stage));
    }

    [Fact]
    public void GetInitialUsefulness_EchoRole_AlwaysZero()
    {
      foreach (int stage in new[] { 2, 3, 4, 5 })
      {
        Assert.Equal(0,
            AutomatizmConsolidationService.GetInitialUsefulness(
                AutomatizmConsolidationService.AutomatizmCreationRole.Echo, stage));
      }
    }

    #endregion

    #region Стартовый запас надёжности

    [Theory]
    [InlineData(2, 20)]
    [InlineData(3, 6)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    public void GetInitialCount_DefaultRole_MatchesMaxCount(int stage, int expected)
    {
      Assert.Equal(expected,
          AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, stage));
      Assert.Equal(expected, AutomatizmConsolidationService.GetMaxCount(stage));
    }

    [Fact]
    public void GetInitialCount_EchoRole_AlwaysZero()
    {
      foreach (int stage in new[] { 2, 3, 4, 5 })
      {
        Assert.Equal(0,
            AutomatizmConsolidationService.GetInitialCount(
                AutomatizmConsolidationService.AutomatizmCreationRole.Echo, stage));
      }
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(3, 3)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    public void GetToleratedNegatives_ShrinksWithStage(int stage, int expected)
    {
      // Чем ниже стадия, тем консервативнее автоматизм: молодая реакция переживает больше промахов,
      // зрелая — меньше (она уже «оплачена» и её сбой дороже по репутации, а не по запасу).
      Assert.Equal(expected, AutomatizmConsolidationService.GetToleratedNegatives(stage));
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(3, 3)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    public void GetInitialCount_HoldsToleratedNegativesThenPassivates(int stage, int tolerated)
    {
      // Запас и цена промаха живут в одной шкале, а число переживаемых промахов задаёт стадия:
      // стадия 2 терпит четыре, стадия 3 — три, стадия 4+ — два. Пассивация — на следующем.
      var atmz = NewAutomatizm(
          usefulness: AutomatizmConsolidationService.GetInitialUsefulness(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, stage),
          count: AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, stage));

      for (int i = 0; i < tolerated; i++)
      {
        Assert.False(AutomatizmConsolidationService.TryPassivate(atmz, -1, stage),
            "стадия " + stage + ": промах " + (i + 1) + " из " + tolerated + " ещё не гасит");
      }

      Assert.True(AutomatizmConsolidationService.TryPassivate(atmz, -1, stage),
          "стадия " + stage + ": промах " + (tolerated + 1) + " должен пассивировать");
      Assert.Equal(-1, atmz.Usefulness);
    }

    #endregion

    #region Порог пассивации

    [Fact]
    public void TryPassivate_Null_ReturnsFalse()
    {
      Assert.False(AutomatizmConsolidationService.TryPassivate(null, -1, 4));
    }

    [Fact]
    public void TryPassivate_StrongNegative_PassivatesAtAnyStage()
    {
      foreach (int stage in new[] { 2, 3, 4, 5 })
      {
        var atmz = NewAutomatizm(usefulness: 5);

        bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -6, stage);

        Assert.True(passivated, "стадия " + stage);
        Assert.Equal(-1, atmz.Usefulness);
        Assert.Equal(1, atmz.Count);
      }
    }

    [Fact]
    public void TryPassivate_WeakNegative_Stage4_KeepsStaff()
    {
      // Ключевой регресс: на стадии осмысления один промах не должен снимать штатность.
      var atmz = NewAutomatizm(usefulness: 3, count: 4);

      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 4);

      Assert.False(passivated);
      Assert.True(atmz.Usefulness >= 0, "полезность не должна уходить в минус от слабого негатива");
      Assert.True(atmz.Count >= 0, "надёжность не уходит ниже нуля");
    }

    [Fact]
    public void TryPassivate_WeakNegative_Stage4_SeriesDoesNotPassivate()
    {
      // Инерция зрелой стадии: серия слабых негативов расходует запас, но в пределах двух промахов
      // штатность держится — укоренившаяся реакция не выбрасывается из-за редких промахов.
      // Запас стадии 4 наименьший (2 × шаг 1), поэтому серия короче, чем на младших стадиях.
      var atmz = NewAutomatizm(usefulness: 3, count: AutomatizmConsolidationService.GetMaxCount(4));

      for (int i = 0; i < AutomatizmConsolidationService.GetToleratedNegatives(4); i++)
        Assert.False(AutomatizmConsolidationService.TryPassivate(atmz, -1, 4));

      Assert.False(atmz.Usefulness < 0);
      Assert.Equal(0, atmz.Count);
    }

    [Fact]
    public void TryPassivate_Stage2_FirstShotOnlyBurnsReserve()
    {
      // Стадия закрепления: запас уверенности (2) и запас надёжности (20) — это пять промахов.
      // Первый снимает пункт убеждённости и шаг надёжности, штатность сохраняется
      // (регресс случая 38: полезность 2 − 1 = 1, а не −1).
      var atmz = NewAutomatizm(
          usefulness: 2,
          count: AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, 2));

      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 2);

      Assert.False(passivated);
      Assert.Equal(1, atmz.Usefulness);
      Assert.Equal(15, atmz.Count);
    }

    [Fact]
    public void TryPassivate_Stage2_SecondWeakNegative_KeepsStaff()
    {
      // Регресс прогона Scenario_10 (пульс 42): раньше второй негатив уже гасил автоматизм,
      // потому что решение принималось только по Usefulness.
      var atmz = NewAutomatizm(
          usefulness: 2,
          count: AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, 2));

      AutomatizmConsolidationService.TryPassivate(atmz, -1, 2);
      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 2);

      Assert.False(passivated);
      Assert.Equal(0, atmz.Usefulness);
      Assert.Equal(10, atmz.Count);
    }

    [Fact]
    public void TryPassivate_Stage2_ExhaustedCount_PassivatesAtZeroUsefulness()
    {
      // Тот же автоматизм, но запас надёжности уже израсходован: тогда нулевая убеждённость
      // действительно означает «проверенность опровергнута».
      var atmz = NewAutomatizm(usefulness: 0, count: 0);

      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 2);

      Assert.True(passivated);
      Assert.Equal(-1, atmz.Usefulness);
    }

    [Fact]
    public void TryPassivate_EchoWithZeroReserve_PassivatesOnFirstNegative()
    {
      // Эхо стартует без запаса надёжности: повтор без собственного вклада не копит репутацию,
      // поэтому первый же промах его гасит — как и до введения стадийной инерции.
      var atmz = NewAutomatizm(
          usefulness: AutomatizmConsolidationService.GetInitialUsefulness(
              AutomatizmConsolidationService.AutomatizmCreationRole.Echo, 2),
          count: AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Echo, 2));

      Assert.True(AutomatizmConsolidationService.TryPassivate(atmz, -1, 2));
      Assert.Equal(-1, atmz.Usefulness);
    }

    [Fact]
    public void TryPassivate_Stage3_ToleratesThreeNegatives()
    {
      // Стадия 3: запас 6 и шаг 2 — три промаха исчерпывают надёжность, четвёртый гасит.
      var atmz = NewAutomatizm(
          usefulness: 1,
          count: AutomatizmConsolidationService.GetInitialCount(
              AutomatizmConsolidationService.AutomatizmCreationRole.Default, 3));

      Assert.False(AutomatizmConsolidationService.TryPassivate(atmz, -1, 3));
      Assert.False(AutomatizmConsolidationService.TryPassivate(atmz, -1, 3));
      Assert.False(AutomatizmConsolidationService.TryPassivate(atmz, -1, 3));
      Assert.True(AutomatizmConsolidationService.TryPassivate(atmz, -1, 3));
      Assert.Equal(-1, atmz.Usefulness);
    }

    [Fact]
    public void TryPassivate_Stage4_WithZeroUsefulness_DoesNotPassivateOnFirstShot()
    {
      // Регресс «одного негатива»: раньше Usefulness 0 − 1 = −1 снимал штатность немедленно.
      // Теперь решение принимает запас надёжности, а он на стадии 4 рассчитан на два промаха
      // (терпение 2 × шаг 1), поэтому первый промах штатность не снимает.
      var atmz = NewAutomatizm(
          usefulness: 0,
          count: AutomatizmConsolidationService.GetMaxCount(4));

      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 4);

      Assert.False(passivated);
      Assert.Equal(0, atmz.Usefulness);
    }

    [Fact]
    public void TryPassivate_Stage4_ExhaustedReserve_Passivates()
    {
      // Инерция не бесконечна: когда запас кончился, слабый негатив тоже гасит.
      var atmz = NewAutomatizm(
          usefulness: 0,
          count: AutomatizmConsolidationService.GetMaxCount(4));

      for (int i = 0; i < AutomatizmConsolidationService.GetMaxCount(4); i++)
        AutomatizmConsolidationService.TryPassivate(atmz, -1, 4);

      Assert.True(AutomatizmConsolidationService.TryPassivate(atmz, -1, 4));
      Assert.Equal(-1, atmz.Usefulness);
    }

    [Fact]
    public void TryPassivate_AlreadyPassivated_KeepsAccumulating()
    {
      var atmz = NewAutomatizm(usefulness: -1, count: 1);

      bool passivated = AutomatizmConsolidationService.TryPassivate(atmz, -1, 4);

      Assert.True(passivated);
      Assert.Equal(-2, atmz.Usefulness);
      Assert.Equal(2, atmz.Count);
    }

    [Fact]
    public void TryPassivate_CountNeverGoesNegative()
    {
      var atmz = NewAutomatizm(usefulness: 10, count: 0);

      AutomatizmConsolidationService.TryPassivate(atmz, -1, 4);

      Assert.True(atmz.Count >= 0);
    }

    #endregion

    private static Automatizm NewAutomatizm(int usefulness, int count = 0) =>
        new Automatizm
        {
          ID = 1,
          BranchID = 100,
          ActionsImageID = 1,
          Usefulness = usefulness,
          Count = count,
          Belief = 0,
          Energy = 5
        };
  }
}

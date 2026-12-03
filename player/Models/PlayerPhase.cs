namespace Molecule.Player.Models;

/// <summary>播放器状态机阶段(方案 §8.2)</summary>
public enum PlayerPhase
{
    /// <summary>上课中(或课间但未确认下课):静默收队</summary>
    InClass,

    /// <summary>已点确认下课,缓冲计时中</summary>
    Buffering,

    /// <summary>课间释放:逐条播报</summary>
    Breaking,

    /// <summary>放学播报中:自动播完所有剩余</summary>
    AfterSchool
}
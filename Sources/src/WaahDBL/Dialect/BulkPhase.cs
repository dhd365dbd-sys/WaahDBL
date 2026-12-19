namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入原生通道的失败阶段（V72）。
    /// <para>
    /// 这是「能否安全降级」的<b>唯一判据</b>：降级成立的充要条件是失败发生在
    /// <b>零数据写入之前</b>。启动期（握手 / 权限检查）失败时目标表尚无一字节写入，
    /// 降级回多行 VALUES 重插不会造成重复；执行期失败说明可能已有部分数据落库，
    /// 降级 = 重复插入 = 脏数据，必须抛出而非降级。
    /// </para>
    /// </summary>
    public enum BulkPhase
    {
        /// <summary>握手 / 权限检查等启动期失败 —— 零数据写入，可安全降级。</summary>
        Handshake = 0,

        /// <summary>已开始写入后的执行期失败 —— 可能有部分数据，降级不安全。</summary>
        Executing = 1
    }
}

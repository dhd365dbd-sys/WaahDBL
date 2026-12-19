using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入（<c>InsertBuilder.ExecuteBulk()</c>）的配置（V72）。
    /// <para>
    /// 用公开 get/set + 默认值（而非 C# 9 的 <c>init</c>）兼容工程锁定的 C# 6 语言版本，
    /// 支持对象初始化器 <c>new BulkConfig { Strategy = … }</c> 写法。
    /// </para>
    /// </summary>
    public sealed class BulkConfig
    {
        /// <summary>通道选择策略（默认 <see cref="BulkStrategy.ForceBulkCopy"/>，不静默降级）。</summary>
        public BulkStrategy Strategy { get; set; }

        /// <summary>分块大小（仅对多行 VALUES 路径生效，默认 2000 行/块）。</summary>
        public int BatchSize { get; set; }

        /// <summary>
        /// 是否允许非事务性通道（默认 false）。预留位，当前实现未使用；
        /// 将来若引入「非事务」的原生通道（如 SS 的某些 bulk 选项），据此裁决。
        /// </summary>
        public bool AllowNonTransactional { get; set; }

        /// <summary>
        /// 用户自定义「是否可安全降级」判定钩子（可选，null 表示未提供）。返回 true 表示该异常+阶段可降级。
        /// 未提供时走框架内建判据：<see cref="BulkPhase.Handshake"/> 可降级、
        /// <see cref="BulkPhase.Executing"/> 不降级。
        /// </summary>
        public Func<Exception, BulkPhase, bool> IsSafeToFallback { get; set; }

        /// <summary>
        /// <b>是否回写数据库生成的自增 Id</b>（默认 false，行为与之前逐字相同）。
        /// <para>
        /// 置 true 时批量插入会改用「带返回值的通道」，并把 Id 回填到实体列表：
        /// PostgreSQL / SQLite 走 <c>RETURNING</c>、Oracle 走 <c>RETURNING … BULK COLLECT</c>、
        /// SQL Server 走 <c>MERGE … OUTPUT</c>（<c>INSERT … OUTPUT</c> 带不出源表列，见 <see cref="BulkPath.StagingMerge"/>）、
        /// MySQL 走多行 <c>VALUES</c> + <c>LAST_INSERT_ID()</c> 推算。
        /// </para>
        /// <para>
        /// ★ <b>代价</b>：<b>MySQL</b> 上必须放弃 <c>LOAD DATA</c>（它分批分配、单语句内不保证连续），
        /// 改用多行 <c>VALUES</c>；<b>其他四家</b>不受影响
        /// （SQL Server 仍用 <c>SqlBulkCopy</c> 灌 staging，只有落目标表那一步换成 <c>MERGE</c>）。
        /// 这是有意的取舍，<see cref="BulkResult.PathUsed"/> 会如实反映走了哪条路。
        /// </para>
        /// <para>
        /// ★ <b>对齐语义</b>：<c>Identities[i]</c> 就是第 <c>i</c> 个实体的 Id（<b>按位置对齐</b>），
        /// 且该实体的主键属性已被回填。
        /// </para>
        /// <para>
        /// ★ <b>为什么不做「按业务列分组匹配」</b>：库端会改写列值（<c>decimal(18,2)</c> 截断、
        /// <c>DEFAULT</c> 填充、<c>datetime2(3)</c> 丢精度）。一旦两行被截断成同一个值，
        /// 分组就会把它们当成同一组、<b>Id 互换</b> —— 数据看起来都对，Id 却错位。
        /// 对齐责任放回方言：谁产生 Id，谁按插入顺序给出来。
        /// </para>
        /// <para>
        /// ★ <b>前置条件</b>：实体必须<b>恰好有一个</b>整型自增主键；复合主键 / 无自增列 / 转换器列
        /// 都会在<b>写库之前</b>抛 <see cref="NotSupportedException"/>（有守卫有用例）。
        /// </para>
        /// </summary>
        public bool ReturnIdentity { get; set; }

        /// <summary>构造配置，全部字段取默认值。</summary>
        public BulkConfig()
        {
            Strategy = BulkStrategy.ForceBulkCopy;
            BatchSize = 2000;
            AllowNonTransactional = false;
            IsSafeToFallback = null;
            ReturnIdentity = false;
        }
    }
}

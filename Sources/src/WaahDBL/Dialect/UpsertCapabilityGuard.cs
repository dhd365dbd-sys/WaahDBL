using System;
using System.Collections.Generic;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// UPSERT 的运行期能力门禁（V70，与 <see cref="TruncateCapabilityGuard"/> 同构的「纯判断」）。
    /// <para>
    /// 三件事，产出 <see cref="UpsertGuardResult"/> 供 <c>UpsertBuilder</c> 后续使用：
    /// </para>
    /// <list type="number">
    /// <item><b>能力位</b>：<c>SupportsUpsert = false</c> → 抛 <c>NotSupportedException</c>（一致性校验，
    /// 当前五家全 true，保留以防未来加第六种方言漏配）。</item>
    /// <item><b>冲突键解析</b>：显式 <c>.On()</c> 给键 → 用之；未给 → 推断 <c>PrimaryKeys</c>（含复合）；
    /// 无主键且未显式 → 抛 <c>InvalidOperationException</c>（冲突键是定位行的依据，不能猜）。</item>
    /// <item><b>跳过无变化裁决</b>：<c>.OnlyUpdateWhenChanged()</c> 且 <c>SupportsUpsertSkipUnchanged = false</c>
    /// （MySQL）→ 按 <c>UnsupportedUpsertBehavior</c> 处置：<c>ThrowException</c> 抛、
    /// <c>Fallback</c> 降级（结果里 <c>SkipUnchangedWasDowngraded = true</c>）。</item>
    /// </list>
    /// </summary>
    internal static class UpsertCapabilityGuard
    {
        /// <summary>
        /// 解析冲突键 + 裁决「跳过无变化」。
        /// </summary>
        /// <param name="dialect">当前方言（只读 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="explicitKeys">显式 <c>.On()</c> 给出的冲突键列（未显式则为空集合）。</param>
        /// <param name="primaryKeys">实体的主键列集合（可为空）。</param>
        /// <param name="skipUnchanged">用户是否调用 <c>.OnlyUpdateWhenChanged()</c>。</param>
        /// <param name="behavior">降级策略（<c>null</c> = 取全局基调，由调用方先折好）。</param>
        /// <param name="identityWritable">
        /// 自增列是否<b>参与插入</b>。
        /// <para>
        /// 恒 <c>false</c>，只有<b>临时表目标</b>为 <c>true</c>：临时表不复制「自增由库生成」的语义，
        /// 它的自增列可以被显式写入（<c>InsertBuilder</c> 同款放行），因此自增列也能当冲突键 ——
        /// 否则「往临时表里按 Id 去重合并」这条最常见的用法会直接被拦下。
        /// </para>
        /// </param>
        /// <returns>裁决结果（最终冲突键 + 是否降级了「跳过无变化」）。</returns>
        /// <exception cref="NotSupportedException">能力位 false，或 skipUnchanged 且能力位 false 且策略为抛。</exception>
        /// <exception cref="InvalidOperationException">无主键且未显式给冲突键。</exception>
        internal static UpsertGuardResult Resolve(
            IDialect dialect,
            IList<ColumnInfo> explicitKeys,
            IList<ColumnInfo> primaryKeys,
            bool skipUnchanged,
            UnsupportedUpsertBehavior behavior,
            bool identityWritable)
        {
            DialectCapabilities caps = dialect.Capabilities;

            if (!caps.SupportsUpsert)
            {
                throw new NotSupportedException(
                    "方言 " + dialect.Name + " 不支持 UPSERT（能力位 SupportsUpsert = false）。",
                    "UPSERT",
                    dialect.Name,
                    null);
            }

            IList<ColumnInfo> keys = ResolveConflictKeys(dialect, explicitKeys, primaryKeys, identityWritable);

            bool downgraded = false;
            if (skipUnchanged && !caps.SupportsUpsertSkipUnchanged)
            {
                // MySQL：SQL 层无法表达「新值 ≠ 旧值才写」。
                if (behavior == UnsupportedUpsertBehavior.ThrowException)
                {
                    throw new NotSupportedException(
                        "方言 " + dialect.Name + " 无法在 SQL 层表达「跳过无变化行」"
                        + "（能力位 SupportsUpsertSkipUnchanged = false；它的 Upsert 语句没有 WHERE 过滤，"
                        + "只能无条件更新）。两条出路：① 去掉 .OnlyUpdateWhenChanged()，接受无条件更新；"
                        + "② 改用 .Config(c => c.Behavior = UnsupportedUpsertBehavior.Fallback) 显式降级，"
                        + "降级后结果 UpsertResult.WasFallback = true。",
                        "UPSERT",
                        dialect.Name,
                        null);
                }

                downgraded = true;
            }

            return new UpsertGuardResult(keys, downgraded);
        }

        /// <summary>
        /// 冲突键：显式优先；未显式则推断主键；两者皆无 → 抛。
        /// <para>
        /// <b>自增列不能当冲突键</b>（V78 修复）：自增列在插入时由数据库生成、被排除在插入列外，
        /// MERGE 的 <c>ON target.id = source.id</c> 会引用一个 source 里根本不存在的列
        /// （SQL Server <c>Invalid column name</c> / Oracle <c>ORA-00904</c>）。因此推断主键时
        /// <b>排除自增主键列</b>：复合主键里混有自增列时用剩余的非自增主键列；主键全是自增列
        /// （如自增单主键）则无法推断，要求显式 <c>.On()</c>。
        /// </para>
        /// </summary>
        private static IList<ColumnInfo> ResolveConflictKeys(
            IDialect dialect,
            IList<ColumnInfo> explicitKeys,
            IList<ColumnInfo> primaryKeys,
            bool identityWritable)
        {
            if (explicitKeys != null && explicitKeys.Count > 0)
            {
                // 显式 .On() 也不允许自增列：自增列不参与插入，source 里没有它，无法作为冲突键。
                // （临时表目标例外 —— 那里自增列是可以显式写值的普通列。）
                if (!identityWritable)
                {
                    for (int i = 0; i < explicitKeys.Count; i++)
                    {
                        if (explicitKeys[i].IsIdentity)
                        {
                            throw new InvalidOperationException(
                                "Upsert 冲突键不能是自增列 “" + explicitKeys[i].ColumnName + "”："
                                + "自增列由数据库生成、不参与插入，source 里没有它，无法在 ON 里比较。"
                                + "请改用非自增的唯一键作为冲突键。");
                        }
                    }
                }

                return explicitKeys;
            }

            if (primaryKeys != null && primaryKeys.Count > 0)
            {
                // 临时表目标：自增列照样参与插入 ⇒ 主键（哪怕全是自增列）可以直接当冲突键。
                if (identityWritable)
                {
                    return primaryKeys;
                }

                // 排除自增主键列：自增列不参与插入，source 里没有它，无法作为冲突键。
                List<ColumnInfo> nonIdentity = null;
                for (int i = 0; i < primaryKeys.Count; i++)
                {
                    if (!primaryKeys[i].IsIdentity)
                    {
                        if (nonIdentity == null)
                        {
                            nonIdentity = new List<ColumnInfo>();
                        }

                        nonIdentity.Add(primaryKeys[i]);
                    }
                }

                if (nonIdentity != null && nonIdentity.Count > 0)
                {
                    return nonIdentity;
                }

                // 主键全是自增列（如自增单主键）：无法从主键推断冲突键，要求显式声明。
                throw new InvalidOperationException(
                    "Upsert 无法确定冲突键：实体的主键全是自增列（自增列由数据库生成、不参与插入，"
                    + "不能作为冲突键）。请显式声明非自增的唯一键作为冲突键："
                    + ".On(s => new { s.某唯一键列1, s.某唯一键列2 })。");
            }

            throw new InvalidOperationException(
                "Upsert 无法确定冲突键：实体没有主键，且未显式调用 .On(...)。"
                + "冲突键是「定位要插入还是更新哪一行」的依据，不能猜测。"
                + "请显式声明：.On(s => new { s.某唯一键列1, s.某唯一键列2 })。");
        }
    }

    /// <summary>
    /// <see cref="UpsertCapabilityGuard.Resolve"/> 的裁决结果。
    /// </summary>
    internal sealed class UpsertGuardResult
    {
        /// <summary>最终冲突键列（显式或推断主键，保证非空）。</summary>
        internal IList<ColumnInfo> ConflictKeys { get; private set; }

        /// <summary>「跳过无变化」是否被降级成了「无条件更新」（MySQL + Fallback 策略）。</summary>
        internal bool SkipUnchangedWasDowngraded { get; private set; }

        internal UpsertGuardResult(IList<ColumnInfo> conflictKeys, bool skipUnchangedWasDowngraded)
        {
            ConflictKeys = conflictKeys;
            SkipUnchangedWasDowngraded = skipUnchangedWasDowngraded;
        }
    }
}

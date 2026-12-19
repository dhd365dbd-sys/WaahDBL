using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// DDL 的运行期能力门禁（D364），与 <see cref="TruncateCapabilityGuard"/> 同构的「纯判断」。
    /// <para>
    /// <b>为什么必须拦事务</b>（2026-12-04 五引擎实测，原生 ADO 与框架事务两条路结果一致）：
    /// </para>
    /// <list type="bullet">
    /// <item>SQL Server / SQLite：DDL 完全受事务保护，前后 DML 一起回滚；</item>
    /// <item>PostgreSQL：可事务（按其官方语义实现，本机 pg_hba 暂不允许测试客户端，见 D364）；</item>
    /// <item><b>MySQL</b>：每条 DDL <b>隐式提交</b>；DDL 之后的 DML 再 <c>Rollback()</c> 也<b>不回滚</b>，
    /// 且<b>不报错</b> —— 调用方以为事务还在，实际早已被提交；</item>
    /// <item><b>Oracle</b>：DDL 前的 DML 被隐式提交；DDL 之后的 DML 才回滚 —— 同样是静默的半截事务。</item>
    /// </list>
    /// <para>
    /// 所以 MySQL / Oracle 在活动事务内调用 DDL 一律抛 <c>InvalidOperationException</c>（能力位
    /// <c>DdlImplicitCommit</c>），与 TRUNCATE / 临时表建删的既有约定一致。
    /// </para>
    /// </summary>
    internal static class DdlCapabilityGuard
    {
        /// <summary>
        /// <b>只渲染</b>时的可用性检查：只要方言实现了 <see cref="IDdlDialect"/> 就放行，
        /// <b>不检查事务</b>（D370）。
        /// <para>
        /// 生成 SQL 文本不碰数据库，事务状态与它无关；把这条检查搬到执行路径才有意义。
        /// 反过来 —— 脚本生成若被事务拦下，用户就无法在事务里先算出迁移语句再提交。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="operation">操作名（只用于报文）。</param>
        /// <returns>方言的 DDL 实现。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言未实现 <see cref="IDdlDialect"/>。</exception>
        internal static IDdlDialect EnsureRenderable(IDialect dialect, string operation)
        {
            IDdlDialect ddlDialect = dialect as IDdlDialect;
            if (ddlDialect == null)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + dialect.Name + "” 没有实现 DDL 渲染（IDdlDialect），" + operation + "在构建期被拒绝。",
                    "DDL",
                    dialect.Name,
                    null);
            }

            return ddlDialect;
        }

        /// <summary>
        /// 方言可用性 + 事务陷阱。返回方言实现，避免调用方再 <c>as</c> 一次。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="inTransaction">是否处于活动事务（Context 自有 <c>BeginTransaction</c> 追踪）。</param>
        /// <param name="operation">操作名（<c>建表</c> / <c>删表</c> / …），只用于报文。</param>
        /// <returns>方言的 DDL 实现。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言未实现 <see cref="IDdlDialect"/>。</exception>
        /// <exception cref="InvalidOperationException">事务内调用 <c>DdlImplicitCommit = true</c> 的方言。</exception>
        internal static IDdlDialect EnsureUsable(IDialect dialect, bool inTransaction, string operation)
        {
            IDdlDialect ddlDialect = EnsureRenderable(dialect, operation);

            if (inTransaction && dialect.Capabilities.DdlImplicitCommit)
            {
                throw new InvalidOperationException(
                    "方言 " + dialect.Name + " 的 DDL 会隐式提交当前事务，不能在事务内执行" + operation + "。"
                    + "实测 MySQL 上连 DDL 之后的 DML 回滚也会静默失效；Oracle 上 DDL 之前的 DML 会被提交。"
                    + "请先 Commit/Rollback 事务再执行 DDL。");
            }

            return ddlDialect;
        }

        /// <summary>
        /// <b>建库 / 删库</b>必须不在事务内（D387）。与 <see cref="EnsureUsable"/> 是两条判据：
        /// <list type="bullet">
        /// <item><see cref="EnsureUsable"/> 只管「这个方言的 DDL 会隐式提交」（MySQL / Oracle）；</item>
        /// <item>本方法管「这个<b>语句本身</b>不许进事务」—— SQL Server 与 PostgreSQL 的
        /// <c>CREATE / DROP DATABASE</c> 都属于这一类（真库实测：SS「not allowed within
        /// multi-statement transaction」、PG <c>25001</c>），哪怕它们的普通 DDL 可回滚。</item>
        /// </list>
        /// <para>
        /// <b>必须放在「方言能不能做」之后判</b>：Oracle / SQLite 根本没有库作用域，
        /// 事务内调用时该看到的是「没有这个能力」，而不是「不能在事务内执行」——
        /// 后者会让人以为提交事务就好了。所以渲染（会抛 <c>DDL.DATABASE</c>）在前，本方法在后。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="inTransaction">是否处于活动事务。</param>
        /// <param name="operation">操作名（<c>建库</c> / <c>删库</c>），只用于报文。</param>
        /// <exception cref="InvalidOperationException">在事务内调用建库 / 删库。</exception>
        internal static void EnsureOutsideTransaction(IDialect dialect, bool inTransaction, string operation)
        {
            if (!inTransaction)
            {
                return;
            }

            throw new InvalidOperationException(
                operation + "不能在事务内执行（方言 " + dialect.Name + "）。"
                + "SQL Server 报「CREATE DATABASE statement not allowed within multi-statement transaction」，"
                + "PostgreSQL 报 25001；MySQL 的 DDL 会隐式提交，事务边界会静默失效。"
                + "请先 Commit / Rollback，再单独执行" + operation + " —— 本库不替你提交或回滚。");
        }

        /// <summary>
        /// 会话级外键检查开关的「事务外」判据（D388）：只有
        /// <see cref="IDdlDialect.SessionForeignKeyChecksRequireOutsideTransaction"/> 为 true 的方言（SQLite）
        /// 在事务内调用会被拒。
        /// <para>
        /// <b>必须排在渲染之后</b>：SQL Server / Oracle 根本没有会话级开关，事务内调用时该看到的是
        /// <c>DDL.FK_CHECK</c>，而不是「不能在事务内执行」—— 后者会让人以为提交事务就好了。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="inTransaction">是否处于活动事务。</param>
        /// <param name="operation">操作名（只用于报文）。</param>
        /// <exception cref="InvalidOperationException">SQLite 在事务内开关会话外键检查。</exception>
        internal static void EnsureSessionForeignKeyToggleUsable(IDialect dialect, bool inTransaction, string operation)
        {
            IDdlDialect ddlDialect = EnsureRenderable(dialect, operation);

            if (!inTransaction || !ddlDialect.SessionForeignKeyChecksRequireOutsideTransaction)
            {
                return;
            }

            throw new InvalidOperationException(
                operation + "不能在事务内执行（方言 " + dialect.Name + "）。"
                + "SQLite 的 PRAGMA foreign_keys 在事务内是静默空操作"
                + "（真库实测：写 OFF 后值仍是 1、孤儿行照样被拒）；"
                + "PostgreSQL / MySQL 的会话开关事务内可用。"
                + "请先 Commit / Rollback，再在事务外开关 —— 本库不替你提交或回滚。");
        }

        /// <summary>
        /// 表结构读取是否可用（D365）。五方言均已实现；第三方 provider 未实现时构建期拒绝。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <returns>方言的表结构读取实现。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言未实现 <see cref="IDdlIntrospectionDialect"/>。</exception>
        internal static IDdlIntrospectionDialect EnsureIntrospectionUsable(IDialect dialect)
        {
            IDdlIntrospectionDialect introspection = dialect as IDdlIntrospectionDialect;
            if (introspection == null)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + dialect.Name + "” 没有实现表结构读取（IDdlIntrospectionDialect），"
                    + "读取表定义在构建期被拒绝。",
                    "DDL.INTROSPECT",
                    dialect.Name,
                    null);
            }

            return introspection;
        }

        /// <summary>
        /// 表存在性检查是否可用（D366）。第三方 provider 未实现时构建期拒绝。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <returns>方言的存在性检查实现。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言未实现 <see cref="IDdlExistenceDialect"/>。</exception>
        internal static IDdlExistenceDialect EnsureExistenceUsable(IDialect dialect)
        {
            IDdlExistenceDialect existence = dialect as IDdlExistenceDialect;
            if (existence == null)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + dialect.Name + "” 没有实现表存在性检查（IDdlExistenceDialect），"
                    + "Schema 检查在构建期被拒绝。",
                    "DDL.EXISTS",
                    dialect.Name,
                    null);
            }

            return existence;
        }

        /// <summary>
        /// 索引读取是否可用（D366）。第三方 provider 未实现时构建期拒绝。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <returns>方言的索引读取实现。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">方言未实现 <see cref="IDdlIndexIntrospectionDialect"/>。</exception>
        internal static IDdlIndexIntrospectionDialect EnsureIndexIntrospectionUsable(IDialect dialect)
        {
            IDdlIndexIntrospectionDialect indexes = dialect as IDdlIndexIntrospectionDialect;
            if (indexes == null)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + dialect.Name + "” 没有实现索引读取（IDdlIndexIntrospectionDialect），"
                    + "Schema 索引检查在构建期被拒绝。",
                    "DDL.INDEXES",
                    dialect.Name,
                    null);
            }

            return indexes;
        }

        /// <summary>
        /// 改列类型是否可用（SQLite 为 false：它没有 <c>ALTER COLUMN</c>，只能重建表）。
        /// <para>
        /// <b>改 / 删默认值也走这里</b>（D379）：SQLite 连 <c>ALTER COLUMN … SET DEFAULT</c> 都没有，
        /// 同一张能力位就是同一件事实，不必为它再造一个位。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <exception cref="WaahDBL.NotSupportedException">能力位 <c>SupportsAlterColumn</c> 为 false。</exception>
        internal static void EnsureAlterColumnSupported(IDialect dialect)
        {
            if (dialect.Capabilities.SupportsAlterColumn)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不支持修改列定义（能力位 SupportsAlterColumn = false）。"
                + "SQLite 没有 ALTER COLUMN，改列只能「建新表 → 灌数据 → 删旧表 → 改名」。"
                + "请用 db.Ado 手工完成迁移，或删除/重建该表。",
                "DDL.ALTER COLUMN",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 注释是否可用（SQLite 为 false：它没有注释语法）。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="where">表注释还是列注释（只用于报文）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">能力位 <c>SupportsDdlComments</c> 为 false。</exception>
        internal static void EnsureCommentsSupported(IDialect dialect, string where)
        {
            if (dialect.Capabilities.SupportsDdlComments)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不支持 DDL 注释（能力位 SupportsDdlComments = false），"
                + where + "注释在构建期被拒绝。SQLite 没有表/列注释语法；"
                + "需要说明请写进应用文档或另建元数据表。",
                "DDL.COMMENT",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 改名是否可用（D369）。五方言均为 true；第三方 provider 未声明时构建期拒绝。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="where">表改名还是列改名（只用于报文）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">能力位 <c>SupportsRename</c> 为 false。</exception>
        internal static void EnsureRenameSupported(IDialect dialect, string where)
        {
            if (dialect.Capabilities.SupportsRename)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不支持" + where + "（能力位 SupportsRename = false），"
                + "在构建期被拒绝。需要改名请用 db.Ado 发方言原句，或手工迁移。",
                "DDL.RENAME",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 能否<b>单独</b>改已有列的注释（D369）。
        /// <para>
        /// 顺序有讲究：先判 <c>SupportsDdlComments</c>（连注释都没有的方言，如 SQLite），
        /// 再判 <c>AltersColumnComment</c>（有注释但改不了单独改的，如 MySQL）。
        /// 直接报后者的报文对 SQLite 用户是误导 —— 它会说「MODIFY 会丢属性」，而 SQLite 根本没这语法。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <exception cref="WaahDBL.NotSupportedException">任一能力位为 false。</exception>
        internal static void EnsureAlterColumnCommentSupported(IDialect dialect)
        {
            EnsureCommentsSupported(dialect, "列");

            if (dialect.Capabilities.AltersColumnComment)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不能单独修改列的注释（能力位 AltersColumnComment = false）。"
                + "MySQL 改列注释只能走 ALTER TABLE … MODIFY COLUMN，而 MODIFY 强制重写完整列定义 —— "
                + "只给注释会把类型 / 可空 / 默认值 / 自增一起丢掉，且不报错。"
                + "请通过 db.Ado 发一条完整写出的 MODIFY COLUMN（类型 / 可空 / 默认值 / 自增 / "
                + "COMMENT 全部写全），本库不替你拼那份定义。",
                "DDL.COMMENT",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 能否<b>事后</b>增删表级约束（D372）。SQLite 为 false：它没有任何 ALTER 增删约束的语法，
        /// 只能「建新表 → 灌数据 → 删旧表 → 改名」重建整表。
        /// </summary>
        /// <param name="dialect">当前方言。</param>
        /// <param name="where">操作名（<c>加主键</c> / <c>删主键</c> / …），只用于报文。</param>
        /// <exception cref="WaahDBL.NotSupportedException">能力位 <c>AltersConstraints</c> 为 false。</exception>
        internal static void EnsureConstraintsAlterable(IDialect dialect, string where)
        {
            if (dialect.Capabilities.AltersConstraints)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不能事后增删表级约束（能力位 AltersConstraints = false），"
                + where + "在构建期被拒绝。SQLite 没有 ALTER TABLE … ADD / DROP CONSTRAINT，"
                + "官方指定的做法是「建新表 → 灌数据 → 删旧表 → 改名」重建整表（12 步流程）；"
                + "本库不代做整表重建（那会重写全部数据与索引，且失败时没有回滚兜底），"
                + "请用 db.Ado 按官方流程手工迁移。",
                "DDL.CONSTRAINT",
                dialect.Name,
                null);
        }
    }
}

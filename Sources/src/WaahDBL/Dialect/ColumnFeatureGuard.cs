using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 列的方言专属特征门禁（D385）：<see cref="DdlColumn.Collate"/>、
    /// <see cref="DdlColumn.IsRowVersion"/>、<see cref="DdlColumn.GeneratedSql"/> 的持久化形态。
    /// <para>
    /// 为什么单独一个类：这三项在五家上的可用性完全不同，而"不支持"的理由各不相同
    /// （Oracle 的 COLLATE 依赖实例参数、行版本在四家是系统列/伪列而不是能建的列、
    /// PG 没有 VIRTUAL 生成列）。判据写五个渲染器里就是五份近似代码，
    /// 漏判的后果是<b>渲染器静默忽略属性、语句成功、列却不是调用方要的那个</b>。
    /// </para>
    /// <para>
    /// 判据全部来自 2026-12-12 的真库探针，报文里引的是引擎原话。
    /// </para>
    /// </summary>
    public static class ColumnFeatureGuard
    {
        /// <summary>
        /// 校验三项列特征在当前方言是否可兑现。
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="column">列定义。</param>
        /// <param name="supportsCollate">本方言是否支持列级 <c>COLLATE</c>（四家 true，Oracle false）。</param>
        /// <param name="supportsRowVersion">本方言是否支持行版本列（只有 SQL Server）。</param>
        /// <param name="supportsStoredGenerated">本方言是否支持持久化生成列（Oracle false）。</param>
        /// <param name="supportsVirtualGenerated">本方言是否支持虚拟（不存储）生成列（PostgreSQL false）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">给了本方言兑现不了的特征。</exception>
        public static void Validate(
            IDialect dialect,
            DdlColumn column,
            bool supportsCollate,
            bool supportsRowVersion,
            bool supportsStoredGenerated,
            bool supportsVirtualGenerated)
        {
            if (!supportsCollate && !string.IsNullOrEmpty(column.Collate))
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 不支持列级 COLLATE（列 \"" + column.Name
                    + "\" 的 Collate = \"" + column.Collate + "\"）。" + CollateReason(dialect.Name),
                    "DDL.COLLATE",
                    dialect.Name,
                    null);
            }

            if (!supportsRowVersion && column.IsRowVersion)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 没有可作为列创建的行版本类型（列 \"" + column.Name
                    + "\" 标了 IsRowVersion）。" + RowVersionReason(dialect.Name),
                    "DDL.ROWVERSION",
                    dialect.Name,
                    null);
            }

            if (string.IsNullOrEmpty(column.GeneratedSql))
            {
                return;
            }

            if (column.Stored && !supportsStoredGenerated)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 不支持持久化生成列（列 \"" + column.Name
                    + "\" 的 Stored = true）。" + GeneratedStorageReason(dialect.Name, true),
                    "DDL.GENERATED",
                    dialect.Name,
                    null);
            }

            if (!column.Stored && !supportsVirtualGenerated)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 不支持虚拟（不存储）生成列（列 \"" + column.Name
                    + "\" 的 Stored = false）。" + GeneratedStorageReason(dialect.Name, false),
                    "DDL.GENERATED",
                    dialect.Name,
                    null);
            }
        }

        /// <summary>
        /// 校验加列位置（D386）：只有 MySQL 有 <c>FIRST</c> / <c>AFTER</c>。
        /// <para>
        /// <b>SQLite 是这一条的关键</b>：它<b>接受</b> <c>ADD COLUMN c INT AFTER a</c> 并把列追加到末尾
        /// （真库实测：顺序 a,b,c,d）—— "接受但不做" 比报错更坏，
        /// 所以这一格必须在本库否决，不能指望引擎报错。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="column">列定义。</param>
        /// <param name="supportsPosition">本方言是否支持加列位置（只有 MySQL）。</param>
        public static void ValidatePosition(IDialect dialect, DdlColumn column, bool supportsPosition)
        {
            if (supportsPosition || column == null)
            {
                return;
            }

            if (!column.First && string.IsNullOrEmpty(column.AfterColumn))
            {
                return;
            }

            string wanted = column.First
                ? "First = true（放到最前）"
                : "AfterColumn = \"" + column.AfterColumn + "\"（放到该列之后）";

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不支持指定加列位置（列 \"" + column.Name + "\" 的 "
                + wanted + "）。" + PositionReason(dialect.Name),
                "DDL.COLUMN POSITION",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 校验改类型的转换表达式（D386）：只有 PostgreSQL 的 <c>USING</c> 能写表达式。
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="column">列定义。</param>
        /// <param name="supportsUsing">本方言是否支持 <c>USING</c>（只有 PostgreSQL）。</param>
        public static void ValidateConvertUsing(IDialect dialect, DdlColumn column, bool supportsUsing)
        {
            if (supportsUsing || column == null || string.IsNullOrEmpty(column.ConvertUsing))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "方言 " + dialect.Name + " 不支持改类型时指定转换表达式（列 \"" + column.Name
                + "\" 的 ConvertUsing = \"" + column.ConvertUsing + "\"）。" + UsingReason(dialect.Name),
                "DDL.COLUMN USING",
                dialect.Name,
                null);
        }

        /// <summary>每种方言「为什么没有加列位置」的准确理由（含 SQLite 的静默丢弃）。</summary>
        private static string PositionReason(string dialectName)
        {
            switch (dialectName)
            {
                case "Sqlite":
                    return "SQLite 的 ADD COLUMN 只能追加到末尾，而且它**不报错** ——"
                        + "真库实测 `ADD COLUMN c INT AFTER a` 语句成功、列却排到最后。"
                        + "既然引擎不会拒绝，就由本库拒绝，免得你以为位置生效了。"
                        + "真要中间插列，只能重建表（建新表 → 灌数据 → 删旧表 → 改名）。";

                case "SqlServer":
                    return "SQL Server 的 ALTER TABLE … ADD 没有位置语法（真库报 Incorrect syntax near 'AFTER'），"
                        + "列一律追加到末尾。列顺序在 SQL Server 上没有语义（SELECT * 的列序不建议依赖）。";

                case "Oracle":
                    return "Oracle 的 ALTER TABLE … ADD 没有位置语法（真库 ORA-01735「无效的 ALTER TABLE 选项」），"
                        + "列一律追加到末尾。";

                default:
                    return "PostgreSQL 的 ALTER TABLE … ADD COLUMN 没有位置语法"
                        + "（真库 42601「语法错误 在 AFTER 或附近」），列一律追加到末尾。";
            }
        }

        /// <summary>每种方言「为什么不能写转换表达式」的准确理由。</summary>
        private static string UsingReason(string dialectName)
        {
            switch (dialectName)
            {
                case "MySql":
                    return "MySQL 的 MODIFY COLUMN 没有写转换表达式的位置，只有隐式转换 ——"
                        + "用 ConvertUsing 表达不了「怎么转」，而静默忽略它等于换一种语义改数据。"
                        + "要控制转换，请先加一个临时列 → UPDATE 写入目标值 → 改名/删旧列。";

                case "SqlServer":
                    return "SQL Server 的 ALTER COLUMN 只有隐式转换，没有 USING 子句。"
                        + "需要显式转换时先加临时列、UPDATE 里写 CAST 表达式，再改名/删旧列。";

                case "Oracle":
                    return "Oracle 没有 USING 关键字，而且改类型本身就要求「该列的值全为空」"
                        + "（真库 ORA-01439「要更改数据类型, 则要修改的列必须为空」）。"
                        + "要保留数据改类型，只能加临时列 → UPDATE 转换 → 改名/删旧列。";

                default:
                    return "该方言无法在改类型时指定转换表达式。";
            }
        }

        /// <summary>每种方言「为什么不能写列级 COLLATE」的准确理由。</summary>
        private static string CollateReason(string dialectName)
        {
            if (dialectName == "Oracle")
            {
                return "Oracle 的列级 COLLATE 是 12.2+ 的功能，且要求实例参数 MAX_STRING_SIZE=EXTENDED；"
                    + "在 STANDARD 库上真库实测报 ORA-43929「设置了参数 MAX_STRING_SIZE=STANDARD 时不允许指定排序规则」。"
                    + "本库不要求你改实例参数，也不给出会在这种库上失败的 DDL —— "
                    + "排序规则请在建库/建表时按实例配置统一，或用 db.Ado 发原句。";
            }

            return "该方言没有列级排序规则。";
        }

        /// <summary>每种方言「为什么没有行版本列」的准确理由（含它真正的等价物）。</summary>
        private static string RowVersionReason(string dialectName)
        {
            switch (dialectName)
            {
                case "PostgreSql":
                    return "PostgreSQL 的行版本是系统列 xmin（真库实测随 UPDATE 变化，UInt32），"
                        + "由引擎自动维护，不能用 DDL 建；建一个 xid 类型的普通列不会有任何自动填充。"
                        + "读版本号请直接 SELECT xmin；当乐观并发标记用也可以，但它有 32 位回卷。";

                case "MySql":
                    return "MySQL 没有行版本类型。唯一近似是 TIMESTAMP … DEFAULT CURRENT_TIMESTAMP "
                        + "ON UPDATE CURRENT_TIMESTAMP，但它是秒级时间戳而不是计数器 ——"
                        + "同一秒内的两次更新拿到完全相同的值（真库实测），拿它当并发标记会静默失效。"
                        + "需要版本号请自己维护一列并在 UPDATE 里 +1。";

                case "Oracle":
                    return "Oracle 的行版本是伪列 ORA_ROWSCN（真库实测随 UPDATE 变化），只能 SELECT，"
                        + "不能建成列；要更精确的粒度还需要建表时开 ROWDEPENDENCIES。"
                        + "读版本请直接 SELECT ORA_ROWSCN。";

                case "Sqlite":
                    return "SQLite 没有行版本概念（只有 rowid，它标识行不标识版本）。"
                        + "需要乐观并发请自己在 UPDATE 的 WHERE 里比对业务列。";

                default:
                    return "该方言没有行版本列。";
            }
        }

        /// <summary>每种方言「为什么这一种生成列形态不可用」的准确理由。</summary>
        private static string GeneratedStorageReason(string dialectName, bool stored)
        {
            if (dialectName == "PostgreSql" && !stored)
            {
                return "PostgreSQL 的生成列只有 STORED 一种形态（VIRTUAL 至今没有），"
                    + "所以 Stored = false 在 PG 上无法兑现 —— 改 Stored = true，"
                    + "或去掉 GeneratedSql 改用视图/查询时计算。";
            }

            if (dialectName == "Oracle" && stored)
            {
                return "Oracle 的生成列只有 VIRTUAL 一种形态（虚拟列不占存储，查询时算），"
                    + "没有 PERSISTED 等价物，所以 Stored = true 无法兑现 —— "
                    + "改 Stored = false；真要物化结果，用物化视图或普通列 + 触发器（本项目不做触发器）。";
            }

            return "该方言没有这种形态的生成列。";
        }
    }
}

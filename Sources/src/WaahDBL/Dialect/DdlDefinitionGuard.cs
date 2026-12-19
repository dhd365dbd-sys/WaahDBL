using System;
using System.Collections.Generic;
using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// DDL 定义的结构校验（D364），供核心层与各方言渲染器共用。
    /// <para>
    /// <b>它是 public 的原因</b>：五个 provider 是独立程序集，渲染前都要做同一套
    /// 「表名 / 列名 / 类型必填、自增与默认值互斥」检查 —— 与
    /// <see cref="QualifiedTableName"/> 同一性质，是「方言实现者的工具」，不是业务 API。
    /// </para>
    /// <para>
    /// 结构错误一律 <see cref="ArgumentException"/>（调用方传错了对象）；
    /// 「两件事在 SQL 里互斥」用 <see cref="WaahDBL.NotSupportedException"/>（如自增 + 默认值）。
    /// </para>
    /// </summary>
    public static class DdlDefinitionGuard
    {
        /// <summary>校验整张表定义（列、索引、唯一约束、外键）。</summary>
        public static void ValidateTable(DdlTable table, string dialectName)
        {
            if (table == null)
            {
                throw new ArgumentNullException("table");
            }

            if (string.IsNullOrEmpty(table.Name))
            {
                throw new ArgumentException("DDL 表名不能为空。", "table");
            }

            if (table.Columns == null || table.Columns.Count == 0)
            {
                throw new ArgumentException("表 " + table.Name + " 至少要有一列。", "table");
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlColumn column = table.Columns[i];
                ValidateColumn(column, dialectName);

                if (!seen.Add(column.Name))
                {
                    throw new ArgumentException(
                        "表 " + table.Name + " 的列名 \"" + column.Name + "\" 重复。", "table");
                }
            }

            if (table.Indexes != null)
            {
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    ValidateIndex(table.Indexes[i], dialectName);
                }
            }

            ValidatePrimaryKeyName(table);

            if (table.UniqueConstraints != null)
            {
                for (int i = 0; i < table.UniqueConstraints.Count; i++)
                {
                    ValidateUnique(table.UniqueConstraints[i]);
                }
            }

            if (table.ForeignKeys != null)
            {
                for (int i = 0; i < table.ForeignKeys.Count; i++)
                {
                    ValidateForeignKey(table.ForeignKeys[i]);
                }
            }

            ValidateCheckConstraints(table);
        }

        /// <summary>
        /// 校验表级检查约束（D376）：表达式非空、名字不重复（<b>含默认名</b>）。
        /// <para>
        /// <b>为什么要连默认名一起查重</b>：默认名是 <c>CK_&lt;表名&gt;</c>，不带序号。
        /// 两条都不命名时渲染出两个同名约束 —— PostgreSQL 报「约束已存在」、
        /// SQL Server 报「对象名重复」、MySQL 报 <c>Duplicate check constraint name</c>，
        /// 而 SQLite <b>照样建表成功</b>（它不保存约束名）。最后一家意味着「同一份代码
        /// 在 SQLite 上绿、在其余三家红」—— 这种不一致必须在构建期消掉。
        /// </para>
        /// </summary>
        /// <param name="table">表定义。</param>
        public static void ValidateCheckConstraints(DdlTable table)
        {
            if (table.CheckConstraints == null || table.CheckConstraints.Count == 0)
            {
                return;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.CheckConstraints.Count; i++)
            {
                DdlTableCheckConstraint check = table.CheckConstraints[i];
                if (check == null)
                {
                    throw new ArgumentException(
                        "表 " + table.Name + " 的第 " + (i + 1) + " 个检查约束定义为 null。", "table");
                }

                ValidateCheckExpression(check.Expression, "table");

                // 复用与事后加约束同一个解析器：默认名口径、'.' 判据都在那里。
                string name = ResolveConstraintName("CK_" + table.Name, check.Name, "table");
                if (!seen.Add(name))
                {
                    throw new ArgumentException(
                        "表 " + table.Name + " 的检查约束名 \"" + name + "\" 重复"
                        + (string.IsNullOrEmpty(check.Name)
                            ? "（都没给名字时默认名都是 CK_" + table.Name + "）"
                            : string.Empty)
                        + "。一张表上的多条 CHECK 必须各自命名 —— 本库不替你编号，"
                        + "编号规则一旦固定就再也改不动，而且与库端自动命名对不上。",
                        "table");
                }
            }
        }

        /// <summary>校验单列定义。</summary>
        public static void ValidateColumn(DdlColumn column, string dialectName)
        {
            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            if (string.IsNullOrEmpty(column.Name))
            {
                throw new ArgumentException("DDL 列名不能为空。", "column");
            }

            // 行版本列（D385）的类型由数据库定（SQL Server 的 ROWVERSION），不需要调用方给类型。
            if (column.ClrType == null && string.IsNullOrEmpty(column.DbType) && !column.IsRowVersion)
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 必须给 ClrType（由方言映射）或 DbType（SQL 类型原文）之一。",
                    "column");
            }

            if (column.Length < 0)
            {
                throw new ArgumentException("列 \"" + column.Name + "\" 的 Length 不能为负。", "column");
            }

            if (column.Precision < 0 || column.Scale < 0)
            {
                throw new ArgumentException("列 \"" + column.Name + "\" 的 Precision / Scale 不能为负。", "column");
            }

            if (column.IsIdentity && !string.IsNullOrEmpty(column.DefaultSql))
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 既标了自增又给了默认值，这在五家数据库上都不合法。"
                    + "二选一：自增由数据库生成，或去掉自增改用默认值。",
                    "DDL.IDENTITY",
                    dialectName,
                    null);
            }

            if (column.IsIdentity && column.ClrType != null)
            {
                Type t = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
                if (t.IsEnum)
                {
                    t = Enum.GetUnderlyingType(t);
                }

                if (!IsIntegral(t))
                {
                    throw new WaahDBL.NotSupportedException(
                        "列 \"" + column.Name + "\" 标了自增，但 ClrType 是 " + t.Name
                        + "。五家的自增列都只能是整数类型（byte / short / int / long 等）。",
                        "DDL.IDENTITY",
                        dialectName,
                        null);
                }
            }

            ValidateIdentityOptions(column, dialectName);
            ValidateDefaultConstraintName(column);
            ValidateGeneratedColumn(column, dialectName);
            ValidateRowVersionColumn(column, dialectName);
        }

        /// <summary>
        /// 校验生成列（D385）：与自增 / 默认值 / 主键互斥，且表达式非空白。
        /// <para>
        /// <b>为什么要互斥而不是静默丢掉</b>：生成列的值由表达式算出来，
        /// 再挂 <c>DEFAULT</c> 或 <c>IDENTITY</c> 在五家上都是非法组合（SQL Server 直接拒绝，
        /// MySQL 报 <c>ER_WRONG_USAGE</c>）；而"主键生成列"在 SQL Server 上要求
        /// <c>PERSISTED</c> 且表达式确定，在 MySQL 上要求 <c>STORED</c> —— 是三家不同的额外条件。
        /// 静默忽略会让调用方以为默认值生效了，静默放行会在某一家上炸。
        /// </para>
        /// </summary>
        /// <param name="column">列定义。</param>
        /// <param name="dialectName">方言名（报文用）。</param>
        private static void ValidateGeneratedColumn(DdlColumn column, string dialectName)
        {
            if (string.IsNullOrEmpty(column.GeneratedSql))
            {
                return;
            }

            if (column.GeneratedSql.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 的 GeneratedSql 是空白字符串。要么给完整表达式，要么置 null 当普通列。",
                    "column");
            }

            if (column.IsIdentity)
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 既标了自增（IsIdentity）又给了生成表达式（GeneratedSql）。"
                    + "生成列的值由表达式算出，五家都不接受再挂 IDENTITY —— 二选一。",
                    "DDL.GENERATED",
                    dialectName,
                    null);
            }

            if (!string.IsNullOrEmpty(column.DefaultSql))
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 既有默认值（DefaultSql）又有生成表达式（GeneratedSql）。"
                    + "生成列的值已经由表达式决定，DEFAULT 无处可去 —— 二选一。",
                    "DDL.GENERATED",
                    dialectName,
                    null);
            }

            if (column.IsPrimary)
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 既是生成列又参与主键。"
                    + "主键生成列在三家上有额外条件（SQL Server 要 PERSISTED 且表达式确定、MySQL 要 STORED、"
                    + "Oracle 的虚拟列根本不能作主键），本库不替你判断这些前置条件 —— "
                    + "真要这么做，请自己声明 PERSISTED（Stored = true）并确认表达式是确定性的，或用普通列。",
                    "DDL.GENERATED",
                    dialectName,
                    null);
            }

            // 生成列 + COLLATE：先给类型再写表达式还是先写表达式，五家的位置规则不一致，
            //   而且 SQL Server 的计算列<b>没有类型</b>，COLLATE 无处安放 ⇒ 不让这个组合成立。
            if (!string.IsNullOrEmpty(column.Collate))
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 既有生成表达式（GeneratedSql）又有排序规则（Collate）。"
                    + "SQL Server 的计算列不能带类型，COLLATE 没有安放位置；其余各家的子句顺序规则也不一致。"
                    + "二选一：要么用普通列 + COLLATE，要么去掉 COLLATE。",
                    "DDL.GENERATED",
                    dialectName,
                    null);
            }
        }

        /// <summary>
        /// 校验行版本列（D385）：与类型 / 默认值 / 自增 / 生成表达式 / 排序规则互斥。
        /// <para>
        /// 行版本列的类型由数据库定死（SQL Server 的 <c>ROWVERSION</c>），
        /// 再给 <see cref="DdlColumn.ClrType"/> 或 <see cref="DdlColumn.DbType"/> 就是两处说法冲突；
        /// 而 PostgreSQL / Oracle 的等价物是<b>系统列 / 伪列</b>，压根不是能建的列 ——
        /// 所以这个属性能不能成立，最终由 <c>ColumnFeatureGuard</c> 按方言判。
        /// </para>
        /// </summary>
        /// <param name="column">列定义。</param>
        /// <param name="dialectName">方言名（报文用）。</param>
        private static void ValidateRowVersionColumn(DdlColumn column, string dialectName)
        {
            if (!column.IsRowVersion)
            {
                return;
            }

            if (column.ClrType != null || !string.IsNullOrEmpty(column.DbType))
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 标了 IsRowVersion，就不能再给 ClrType / DbType —— "
                    + "行版本列的类型由数据库定（SQL Server 是 ROWVERSION），两处说法会冲突。",
                    "column");
            }

            if (!string.IsNullOrEmpty(column.GeneratedSql) || !string.IsNullOrEmpty(column.DefaultSql)
                || column.IsIdentity || !string.IsNullOrEmpty(column.Collate))
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 标了 IsRowVersion，就不能再带生成表达式 / 默认值 / 自增 / 排序规则。"
                    + "行版本值由数据库在每次写入时自动生成，调用方给的任何值都不生效。",
                    "DDL.ROWVERSION",
                    dialectName,
                    null);
            }
        }

        /// <summary>
        /// 校验默认值约束名（D378）。两条判据：给了名字就必须有默认值、名字不能带 <c>.</c>。
        /// <para>
        /// 第一条与 <see cref="ValidatePrimaryKeyName"/> 同形：没有默认值却给了名字，
        /// 渲染器会跳过整个 <c>DEFAULT</c> 子句，名字<b>凭空消失且不报错</b> ——
        /// 调用方以为建出了一个能按名删的默认约束。
        /// </para>
        /// </summary>
        private static void ValidateDefaultConstraintName(DdlColumn column)
        {
            if (string.IsNullOrEmpty(column.DefaultConstraintName))
            {
                return;
            }

            if (string.IsNullOrEmpty(column.DefaultSql))
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 给了 DefaultConstraintName（" + column.DefaultConstraintName
                    + "），但没有 DefaultSql —— 这个名字不会被渲染，默认值也不会建出来。"
                    + "请给 DefaultSql，或去掉 DefaultConstraintName。",
                    "column");
            }

            ValidateDefaultNameFormat(column.DefaultConstraintName, "column");
        }

        /// <summary>
        /// 校验「改默认值」的入参（D379）：表达式非空 + 约束名（若给）是裸名。
        /// <para>
        /// <b>空表达式为什么必须拦</b>：它有两个「说不清」的下场 —— 渲染成 <c>SET DEFAULT</c>
        /// 是语法错，渲染成「跳过整个子句」则是静默什么都没做。想删默认值有专门的
        /// <c>DropColumnDefault</c>，语义不会被「传空」这手混淆。
        /// </para>
        /// <para>
        /// <b>名字只判格式、不判方言</b>：能不能兑现这个名字是每个方言自己的事实（只有 SQL Server
        /// 有具名默认约束），那由渲染器抛；这里只判<b>所有方言都成立</b>的形式约束。
        /// </para>
        /// </summary>
        /// <param name="defaultSql">默认值表达式（原样进 SQL）。</param>
        /// <param name="constraintName">默认值约束名，可为 null。</param>
        public static void ValidateColumnDefault(string defaultSql, string constraintName)
        {
            if (string.IsNullOrEmpty(defaultSql) || defaultSql.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "默认值表达式不能为空。要删掉默认值请用 DropColumnDefault —— "
                    + "空表达式要么渲染成一条语法错的 SET DEFAULT，要么被整段跳过而悄悄没做。",
                    "defaultSql");
            }

            ValidateDefaultNameFormat(constraintName, "constraintName");
        }

        /// <summary>删默认值时只需要判名字格式（没有表达式可判）。</summary>
        /// <param name="constraintName">默认值约束名，可为 null。</param>
        public static void ValidateDefaultConstraintNameFormat(string constraintName)
        {
            ValidateDefaultNameFormat(constraintName, "constraintName");
        }

        /// <summary>
        /// 默认值约束名的形式判据（D378 / D379 共用一份）：不能是空白、不能带 <c>.</c>。
        /// <para>
        /// 带点意味着调用方把它写成了限定名（<c>schema.table.constraint</c>），而
        /// <c>ADD / DROP CONSTRAINT</c> 只收裸名 —— 放行会渲染出 <c>"a.b.c"</c> 这种
        /// 「单个标识符」，数据库报的是「约束不存在」，排查时人会一直盯着 schema 看。
        /// </para>
        /// </summary>
        private static void ValidateDefaultNameFormat(string constraintName, string paramName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                return;
            }

            if (constraintName.Trim().Length == 0)
            {
                throw new ArgumentException("默认值约束名不能是空白。", paramName);
            }

            if (constraintName.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "默认值约束名不能包含 '.'（" + constraintName + "）。"
                    + "约束名是裸名，schema 由表本身决定。",
                    paramName);
            }
        }

        /// <summary>
        /// 校验自增的种子 / 步长（D371）。
        /// <para>
        /// 三条判据：给了参数却不是自增列 / 步长为 0 / 方言不支持。
        /// 共同点是<b>静默忽略比抛更坏</b> —— 调用方以为种子生效了，实际从 1 开始，
        /// 而且要到「插入第一条数据」时才可能发现。
        /// </para>
        /// </summary>
        private static void ValidateIdentityOptions(DdlColumn column, string dialectName)
        {
            if (column.IdentitySeed == null && column.IdentityIncrement == null)
            {
                return;
            }

            if (!column.IsIdentity)
            {
                throw new WaahDBL.NotSupportedException(
                    "列 \"" + column.Name + "\" 给了 IdentitySeed / IdentityIncrement，但没有标 IsIdentity。"
                    + "非自增列上没有「种子 / 步长」的位置，这两个值会被静默丢掉。"
                    + "要自增请同时设 IsIdentity = true；否则请去掉这两个值。",
                    "DDL.IDENTITY",
                    dialectName,
                    null);
            }

            if (column.IdentityIncrement == 0)
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 的 IdentityIncrement 不能为 0（自增步长为 0 会产生重复键）。",
                    "column");
            }
        }

        private static bool IsIntegral(Type t)
        {
            return t == typeof(byte) || t == typeof(sbyte)
                || t == typeof(short) || t == typeof(ushort)
                || t == typeof(int) || t == typeof(uint)
                || t == typeof(long) || t == typeof(ulong);
        }

        /// <summary>校验索引定义。</summary>
        public static void ValidateIndex(DdlIndex index, string dialectName)
        {
            if (index == null)
            {
                throw new ArgumentNullException("index");
            }

            if (string.IsNullOrEmpty(index.Name))
            {
                throw new ArgumentException("DDL 索引名不能为空。", "index");
            }

            if (index.Columns == null || index.Columns.Count == 0)
            {
                throw new ArgumentException("索引 " + index.Name + " 至少要有一列。", "index");
            }

            for (int i = 0; i < index.Columns.Count; i++)
            {
                DdlIndexColumn column = index.Columns[i];

                // 名字为 null 的元素会被渲染成 "[]"（引用符里空串），数据库报的是
                // 「语法错误」，用户看不出是自己漏填了 —— 在构建期就拦掉。
                if (column == null)
                {
                    throw new ArgumentException(
                        "索引 " + index.Name + " 的第 " + (i + 1) + " 个列定义为 null。", "index");
                }

                ValidateIndexColumn(column, index.Name, i);
            }

            ValidateIndexFilter(index);
            ValidateIndexIncludes(index);
            ValidateIndexMethod(index);
        }

        /// <summary>
        /// 校验索引方法名（D383）：给了就必须是<b>合法标识符</b>。
        /// <para>
        /// <b>为什么不做白名单</b>：PostgreSQL 允许扩展注册新访问方法（<c>hnsw</c>、
        /// <c>ivfflat</c> 等），白名单会把合法用法挡在门外。这里只保证它拼得进
        /// <c>USING &lt;method&gt;</c> 而不会变成注入或语法垃圾。
        /// </para>
        /// <para>
        /// <b>全空白与非法字符都拦</b>：前者渲染成悬空的 <c>USING</c>，后者通常被数据库报成
        /// 「语法错误」，报文指不出是哪个索引 —— 在构建期拦才有可读的报文。
        /// </para>
        /// </summary>
        /// <param name="index">索引定义。</param>
        private static void ValidateIndexMethod(DdlIndex index)
        {
            if (string.IsNullOrEmpty(index.Method))
            {
                return;
            }

            if (index.Method.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "索引 " + index.Name + " 的 Method 是空白字符串。用默认方法（btree）请留 null，"
                    + "要用别的方法请给方法名（例如 \"gin\"）。",
                    "index");
            }

            if (!IsIdentifier(index.Method))
            {
                throw new ArgumentException(
                    "索引 " + index.Name + " 的 Method \"" + index.Method + "\" 不是合法标识符。"
                    + "方法名只能由字母、数字、下划线与 $ 组成且不能以数字开头 —— "
                    + "它会被原样拼进 USING <方法>。",
                    "index");
            }
        }

        /// <summary>
        /// 标识符形态判定（与 P-17 的保存点名口径同构）：<c>[A-Za-z_][A-Za-z0-9_$]*</c>。
        /// </summary>
        /// <param name="value">待判定的字符串。</param>
        /// <returns>合法返回 true。</returns>
        private static bool IsIdentifier(string value)
        {
            if (value.Length == 0)
            {
                return false;
            }

            char first = value[0];
            if (!(char.IsLetter(first) || first == '_'))
            {
                return false;
            }

            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '$'))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 校验单个索引键列（D368 列名 / D381 表达式与前缀长度）。
        /// <para>
        /// <b>三态必须恰择其一</b>：普通列（<see cref="DdlIndexColumn.Name"/>）、
        /// 表达式（<see cref="DdlIndexColumn.Expression"/>）。两个都给时渲染器无从选择 ——
        /// 若让列名优先，用户以为建了函数索引、实际建了个普通列索引（语句成功、查询仍用不上）；
        /// 若让表达式优先，那一列就永远进不了索引。两种都是静默的语义改变，所以在构建期拦。
        /// </para>
        /// <para>
        /// <b>前缀长度与表达式不能并存</b>：MySQL 的函数索引不接受前缀长度，
        /// 两者同时给是定义矛盾，不是「两个都生效」。
        /// </para>
        /// </summary>
        /// <param name="column">索引键列。</param>
        /// <param name="indexName">索引名（只用于报文）。</param>
        /// <param name="position">列在索引里的序号（从 0 起，只用于报文）。</param>
        /// <remarks>
        /// <b>public 的原因</b>：<c>SchemaApi.ValidateDesiredIndexes</c> 的期望侧也要判同一件事。
        /// 那里原先自己写了一份「列名不能为空」，D381 加表达式后若只改渲染侧，
        /// 「<c>db.Ddl.CreateIndex</c> 能建、<c>SchemaCompareOptions.Indexes</c> 直接拒」——
        /// 同一个 <see cref="DdlIndex"/> 在两个出口行为不同（P-01）。
        /// </remarks>
        public static void ValidateIndexColumn(DdlIndexColumn column, string indexName, int position)
        {
            bool hasName = !string.IsNullOrEmpty(column.Name);
            bool hasExpression = column.Expression != null;

            if (!hasName && !hasExpression)
            {
                throw new ArgumentException(
                    "索引 " + indexName + " 的第 " + (position + 1) + " 个键既没有列名也没有表达式。"
                    + "普通列请写 Name，函数 / 计算键请写 Expression（例如 lower(email)）。",
                    "index");
            }

            if (hasName && hasExpression)
            {
                throw new ArgumentException(
                    "索引 " + indexName + " 的键 \"" + column.Name + "\" 同时给了 Name 和 Expression。"
                    + "只能二选一：要么是表上的列，要么是一个表达式 —— "
                    + "同时给时哪边优先都会静默改变索引的语义。",
                    "index");
            }

            if (hasExpression && column.Expression.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "索引 " + indexName + " 的第 " + (position + 1) + " 个键的 Expression 是空白字符串。"
                    + "表达式要写完整（例如 lower(email)），外层括号由渲染器补。",
                    "index");
            }

            if (column.PrefixLength.HasValue)
            {
                if (column.PrefixLength.Value <= 0)
                {
                    throw new ArgumentException(
                        "索引 " + indexName + " 的键 \"" + (column.Name ?? column.Expression)
                        + "\" 的前缀长度是 " + column.PrefixLength.Value + "。"
                        + "前缀长度必须是正整数；整列进键请留 null。",
                        "index");
                }

                if (hasExpression)
                {
                    throw new ArgumentException(
                        "索引 " + indexName + " 的键 \"" + column.Expression
                        + "\" 同时给了 Expression 和 PrefixLength。"
                        + "函数索引不接受前缀长度 —— 两者不是叠加，是定义矛盾。",
                        "index");
                }
            }
        }

        /// <summary>
        /// 校验部分索引的谓词（D376）：给了就必须有内容。
        /// <para>
        /// <b>只拦空白，不解析语法</b>：谓词是原样 SQL（与 <c>DdlColumn.Check</c> 同一口径），
        /// 本库不改写。但全空白会渲染成悬空的 <c>WHERE</c>，数据库报的是一句无从下手的
        /// 语法错误 —— 在构建期拦掉，报文才指得出是哪个索引。
        /// </para>
        /// </summary>
        private static void ValidateIndexFilter(DdlIndex index)
        {
            if (index.Filter != null && index.Filter.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "索引 " + index.Name + " 的 Filter 是空白字符串。不要过滤请留 null，"
                    + "要过滤请给完整谓词（例如 \"status = 'active'\"）。",
                    "index");
            }
        }

        /// <summary>
        /// 校验 <c>INCLUDE</c> 覆盖列（D376）：非空、不重复、<b>不与键列重名</b>。
        /// <para>
        /// 第三条是硬判据：同一列既在键里又在 <c>INCLUDE</c> 里，SQL Server 报
        /// 「列名在索引中多次指定」，PostgreSQL 报「column appears twice」—— 都是执行期语法错误。
        /// </para>
        /// </summary>
        private static void ValidateIndexIncludes(DdlIndex index)
        {
            if (index.IncludeColumns == null || index.IncludeColumns.Count == 0)
            {
                return;
            }

            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < index.Columns.Count; i++)
            {
                // 表达式键（D381）没有列名，不参与「与 INCLUDE 重名」的判据 ——
                // 它的值来自表达式，不会与某个覆盖列同名。
                if (!string.IsNullOrEmpty(index.Columns[i].Name))
                {
                    keys.Add(index.Columns[i].Name);
                }
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < index.IncludeColumns.Count; i++)
            {
                string column = index.IncludeColumns[i];
                if (string.IsNullOrEmpty(column))
                {
                    throw new ArgumentException(
                        "索引 " + index.Name + " 的第 " + (i + 1) + " 个 INCLUDE 列名为空。", "index");
                }

                if (keys.Contains(column))
                {
                    throw new ArgumentException(
                        "索引 " + index.Name + " 的列 \"" + column + "\" 既是键列又在 INCLUDE 里。"
                        + "覆盖列只放非键列 —— 同一列出现两次，SQL Server 与 PostgreSQL 都报错。",
                        "index");
                }

                if (!seen.Add(column))
                {
                    throw new ArgumentException(
                        "索引 " + index.Name + " 的 INCLUDE 列 \"" + column + "\" 重复。", "index");
                }
            }
        }

        /// <summary>
        /// 校验事后加约束的列清单（D372 / D373）：至少要一列、名字非空、<b>精确重复</b>要拦。
        /// <para>
        /// <b>为什么用区分大小写的比较</b>：SQL Server / MySQL / SQLite 的标识符不区分大小写，
        /// <c>["id", "ID"]</c> 在它们那儿是真重复；但 PostgreSQL / Oracle 的引用标识符区分大小写，
        /// <c>"id"</c> 与 <c>"ID"</c> 是两列、这种约束<b>合法</b>。按忽略大小写拦会误伤后两家，
        /// 所以只拦精确重复，大小写变体留给数据库自己判断。
        /// </para>
        /// <para>
        /// <b>主键 / 唯一 / 外键共用这一份</b>（D373）：三条判据完全一样，各写一遍就会出现
        /// 「唯一约束拦了空名、外键没拦」这种只有一条通道能挡的分歧。
        /// </para>
        /// </summary>
        /// <param name="columns">约束涉及的列清单（本表一侧）。</param>
        /// <param name="table">表名（只用于报文）。</param>
        /// <param name="operation">操作名（<c>加主键</c> / <c>加唯一约束</c> / <c>加外键</c>），只用于报文。</param>
        public static void ValidateConstraintColumns(IList<string> columns, string table, string operation)
        {
            if (columns == null || columns.Count == 0)
            {
                throw new ArgumentException(
                    "给表 " + table + operation + "至少要指定一列（约束不能是空列集）。", "columns");
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < columns.Count; i++)
            {
                string column = columns[i];
                if (string.IsNullOrEmpty(column))
                {
                    throw new ArgumentException(
                        "给表 " + table + operation + "时，第 " + (i + 1) + " 个列名为空。", "columns");
                }

                if (!seen.Add(column))
                {
                    throw new ArgumentException(
                        "给表 " + table + operation + "时列 \"" + column + "\" 重复。"
                        + "同一列在约束里出现两次，五家都会在执行期报错 —— 请先去重。",
                        "columns");
                }
            }
        }

        /// <summary>校验事后加主键的列清单（D372）。委托 <see cref="ValidateConstraintColumns"/>。</summary>
        /// <param name="columns">主键列清单。</param>
        /// <param name="table">表名（只用于报文）。</param>
        public static void ValidatePrimaryKeyColumns(IList<string> columns, string table)
        {
            ValidateConstraintColumns(columns, table, "加主键");
        }

        /// <summary>
        /// 解析约束名（D372 / D373）：调用方给了就用它，否则用 <paramref name="defaultName"/>；
        /// 两种情形都要拦 <c>.</c>。
        /// <para>
        /// <b>为什么统一收在这里</b>：主键 / 唯一 / 外键 / 检查四种约束各有默认前缀
        /// （<c>PK_</c> / <c>UQ_</c> / <c>FK_</c> / <c>CK_</c>），但「能不能带点、能不能为空」
        /// 是同一条判据。只留默认名拼装给调用方，校验只有一份。
        /// </para>
        /// </summary>
        /// <param name="defaultName">未给名字时使用的默认名（调用方拼好，非空）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null / 空。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolveConstraintName(string defaultName, string constraintName, string paramName = "constraintName")
        {
            string name = string.IsNullOrEmpty(constraintName) ? defaultName : constraintName;

            // 与 D369 的改名同一条判据：约束名是裸名，带 '.' 会被引用成单个标识符 "a.b"，
            //   建出来的约束名里就带点 —— 事后按名删除时极难排查。
            if (name.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "约束名不能包含 '.'（" + name + "）。约束名是裸名，schema 由表本身决定。",
                    paramName);
            }

            return name;
        }

        /// <summary>
        /// 解析主键约束名（D372）：未给名字时默认 <c>PK_&lt;表名&gt;</c>，
        /// 与 <c>RenderCreateTable</c> 的自动命名保持同一口径。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolvePrimaryKeyName(string table, string constraintName, string paramName = "constraintName")
        {
            return ResolveConstraintName("PK_" + table, constraintName, paramName);
        }

        /// <summary>
        /// 解析唯一约束名（D373）：未给名字时默认 <c>UQ_&lt;表名&gt;_&lt;首列&gt;</c> ——
        /// 与五个方言的 <c>AppendUniqueConstraints</c> 建表口命名<b>完全同一口径</b>，
        /// 所以「建表时不命名 → 事后按默认名删」能对上。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">约束列（至少一列，只看首列用于默认名）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolveUniqueConstraintName(
            string table, IList<string> columns, string constraintName, string paramName = "constraintName")
        {
            return ResolveConstraintName("UQ_" + table + "_" + RequireFirstColumn(columns, table, "唯一约束"), constraintName, paramName);
        }

        /// <summary>
        /// 解析外键约束名（D373）：未给名字时默认 <c>FK_&lt;表名&gt;_&lt;首列&gt;</c>，
        /// 与建表口 <c>AppendForeignKeys</c> 同一口径。
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="columns">本表一侧的约束列（至少一列，只看首列用于默认名）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolveForeignKeyName(
            string table, IList<string> columns, string constraintName, string paramName = "constraintName")
        {
            return ResolveConstraintName("FK_" + table + "_" + RequireFirstColumn(columns, table, "外键"), constraintName, paramName);
        }

        /// <summary>
        /// 解析检查约束名（D373）：未给名字时默认 <c>CK_&lt;表名&gt;</c>。
        /// <para>
        /// <b>与主键同形的单数默认名</b>：主键天然只有一个所以安全；检查约束可以有多个，
        /// 第二条第默认名的 CHECK 会撞名（数据库报「已存在」）。要加多条请显式命名 ——
        /// 本库不替你编号（编号规则一旦定下就再也改不动，且与库端自动命名对不上）。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolveCheckConstraintName(string table, string constraintName, string paramName = "constraintName")
        {
            return ResolveConstraintName("CK_" + table, constraintName, paramName);
        }

        /// <summary>
        /// 解析默认值约束名（D379）：未给名字时默认 <c>DF_&lt;表名&gt;_&lt;列名&gt;</c>。
        /// <para>
        /// <b>只有 SQL Server 走这里</b>（其余四家的默认值不是可命名对象，渲染器直接抛）。
        /// 名字与 <c>SetColumnDefault</c> / <c>DropColumnDefault</c> <b>同一口径</b> ——
        /// 「设的时候不命名 → 删的时候不命名」能对上。
        /// </para>
        /// <para>
        /// <b>这个默认名的适用边界</b>：只覆盖「本库的 <c>SetColumnDefault</c> 建出来的」默认值。
        /// 建表时内联写的 <c>DEFAULT</c>（<c>CreateTable</c> / <c>AddColumn</c>）如果不给
        /// <c>DefaultConstraintName</c>，SQL Server 会自己生成 <c>DF__t__c__1A2B3C</c> 这种带哈希的名字，
        /// 事后按 <c>DF_t_c</c> 删不掉 —— 那种情况要先读 <c>DdlColumn.DefaultConstraintName</c> 再显式传。
        /// </para>
        /// </summary>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="column">列名（裸名）。</param>
        /// <param name="constraintName">调用方给的约束名，可为 null。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>可直接进 SQL 的约束名（非空）。</returns>
        public static string ResolveDefaultConstraintName(
            string table, string column, string constraintName, string paramName = "constraintName")
        {
            return ResolveConstraintName("DF_" + table + "_" + column, constraintName, paramName);
        }

        /// <summary>
        /// 校验检查约束的表达式（D373）：<b>原样进 SQL</b>，只拦「空」。
        /// <para>
        /// 不做语法解析、不加引号（与 <see cref="DdlColumn.Check"/> 同一口径）。
        /// 表达式里引用的列名必须与建表时一致 —— Oracle 尤其严格：
        /// 引用符建出来的 <c>"qty"</c> 在表达式里写成 <c>qty</c> 会 ORA-00904（D371 的坑）。
        /// </para>
        /// </summary>
        /// <param name="checkExpression">检查表达式（不含外层 <c>CHECK (…)</c>）。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        public static void ValidateCheckExpression(string checkExpression, string paramName)
        {
            if (string.IsNullOrEmpty(checkExpression))
            {
                throw new ArgumentException(
                    "检查约束的表达式不能为空。给的是 CHECK (…) 括号里的那一段，例如 \"qty > 0\"。",
                    paramName);
            }
        }

        /// <summary>删约束时必须给名字：没有默认名可推断（唯一 / 外键的默认名依赖列，删时不复现）。</summary>
        /// <param name="constraintName">约束名。</param>
        /// <param name="kind">约束种类（<c>唯一约束</c> / <c>外键</c> / <c>检查约束</c>），只用于报文。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        /// <returns>校验过的约束名。</returns>
        public static string RequireConstraintName(string constraintName, string kind, string paramName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                throw new ArgumentException(
                    "删除" + kind + "必须给出约束名 —— 数据库按名字删，而默认名（UQ_/FK_/CK_ 拼列名）"
                    + "在删除时无法复现。请先用 db.Schema 读出实际约束名，或显式传名字。",
                    paramName);
            }

            return ResolveConstraintName(constraintName, constraintName, paramName);
        }

        private static string RequireFirstColumn(IList<string> columns, string table, string kind)
        {
            if (columns == null || columns.Count == 0 || string.IsNullOrEmpty(columns[0]))
            {
                throw new ArgumentException(
                    "给表 " + table + " 加" + kind + "时列清单为空，无法拼出默认约束名。"
                    + "请显式给列，或直接给约束名。",
                    "columns");
            }

            return columns[0];
        }

        /// <summary>
        /// 校验约束改名（D375）的两端名字：旧名必填且是裸名，新名按 <see cref="ValidateRenameTarget"/> 判。
        /// <para>
        /// <b>为什么旧名也要判 <c>.</c></b>：约束名里带点说明调用方把它写成了限定名
        /// （<c>schema.table.constraint</c>），而 <c>RENAME CONSTRAINT</c> 只收裸名 ——
        /// 放行会渲染出 <c>"a.b.c"</c> 这种「单个标识符」，数据库报的是「约束不存在」，
        /// 排查时人会一直盯着 schema 看。
        /// </para>
        /// <para>
        /// <b>为什么旧名没有默认值</b>：加约束时默认名能从表名 + 列推出来，改名时一个都没有 ——
        /// 目标约束只能靠这个名字定位，所以它必填（与删约束同一判据）。
        /// </para>
        /// </summary>
        /// <param name="constraintName">现有约束名（必填）。</param>
        /// <param name="newName">新约束名（裸名）。</param>
        public static void ValidateConstraintRename(string constraintName, string newName)
        {
            if (string.IsNullOrEmpty(constraintName))
            {
                throw new ArgumentException(
                    "约束改名必须给出「现有」约束名 —— 它是语句里唯一能定位目标的东西，没有默认值可推断。"
                    + "请先用 db.Schema.ReadDefinitions 读出实际约束名，或显式传名字。",
                    "constraintName");
            }

            if (constraintName.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "现有约束名不能包含 '.'（" + constraintName + "）。"
                    + "RENAME CONSTRAINT 只收裸名，schema 由表本身决定。",
                    "constraintName");
            }

            ValidateRenameTarget(newName, "newName");
        }

        /// <summary>
        /// 校验索引改名（D376）的两端名字：与 <see cref="ValidateConstraintRename"/> 同一判据
        /// （旧名必填且是裸名、新名按 <see cref="ValidateRenameTarget"/> 判），只是报文换成索引。
        /// <para>
        /// <b>为什么另开一个而不是复用约束那个</b>：两者判据一样，但报文里的「怎么找回名字」
        /// 完全不同（约束用 <c>db.Schema.ReadDefinitions</c>，索引要读 <c>TableDefinition.Indexes</c>）。
        /// 报文是构建期否决唯一能给出的线索，含糊等于没给。
        /// </para>
        /// </summary>
        /// <param name="indexName">现有索引名（必填）。</param>
        /// <param name="newName">新索引名（裸名）。</param>
        public static void ValidateIndexRename(string indexName, string newName)
        {
            if (string.IsNullOrEmpty(indexName))
            {
                throw new ArgumentException(
                    "索引改名必须给出「现有」索引名 —— 它是语句里唯一能定位目标的东西，没有默认值可推断。"
                    + "请先用 db.Schema.ReadDefinitions 读出表的 Indexes 清单，或显式传名字。",
                    "indexName");
            }

            if (indexName.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "现有索引名不能包含 '.'（" + indexName + "）。索引名是裸名，schema 由表本身决定。",
                    "indexName");
            }

            ValidateRenameTarget(newName, "newName");
        }

        /// <summary>
        /// 校验改名的新名字（D369）。新名字会进 SQL 标识符位置，为空或含 schema 分隔符都渲染不出合法语句。
        /// </summary>
        /// <param name="newName">新的表名或列名。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        public static void ValidateRenameTarget(string newName, string paramName)
        {
            if (string.IsNullOrEmpty(newName))
            {
                throw new ArgumentException("改名的新名字不能为空。", paramName);
            }

            // 新名字里带 '.' 是「想顺手迁 schema」的常见误解：RENAME TO 只收裸名字，
            //   带点的名字会被引用成单个标识符 "a.b"，建出一个名字里就有点的表，事后极难排查。
            if (newName.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "改名的新名字不能包含 '.'（" + newName + "）。RENAME 只改名字，不迁 schema。",
                    paramName);
            }
        }

        /// <summary>
        /// 校验主键约束名（D371）。两条判据：不能带 <c>.</c>、给了名字就必须真有主键列。
        /// <para>
        /// 第二条尤其重要：没有主键却给了名字，渲染器会跳过整个 <c>PRIMARY KEY</c> 子句，
        /// 名字<b>凭空消失且不报错</b> —— 调用方会以为主键建出来了。
        /// </para>
        /// </summary>
        private static void ValidatePrimaryKeyName(DdlTable table)
        {
            if (string.IsNullOrEmpty(table.PrimaryKeyName))
            {
                return;
            }

            if (table.PrimaryKeyName.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    "主键约束名不能包含 '.'（" + table.PrimaryKeyName + "）。"
                    + "约束名是裸名，schema 由表本身决定。",
                    "table");
            }

            for (int i = 0; i < table.Columns.Count; i++)
            {
                if (table.Columns[i].IsPrimary)
                {
                    return;
                }
            }

            throw new ArgumentException(
                "表 " + table.Name + " 给了 PrimaryKeyName（" + table.PrimaryKeyName
                + "），但没有任何列标 IsPrimary —— 这个名字不会被渲染，主键也不会建出来。"
                + "请给主键列标 IsPrimary，或去掉 PrimaryKeyName。",
                "table");
        }

        /// <summary>校验组合唯一约束。</summary>
        public static void ValidateUnique(DdlUniqueConstraint unique)
        {
            if (unique == null)
            {
                throw new ArgumentNullException("unique");
            }

            if (unique.Columns == null || unique.Columns.Count < 2)
            {
                throw new ArgumentException("组合唯一约束至少要两列（单列唯一请用 DdlColumn.IsUnique）。", "unique");
            }

            for (int i = 0; i < unique.Columns.Count; i++)
            {
                if (string.IsNullOrEmpty(unique.Columns[i]))
                {
                    throw new ArgumentException("组合唯一约束的列名不能为空。", "unique");
                }
            }
        }

        /// <summary>校验外键。</summary>
        public static void ValidateForeignKey(DdlForeignKey foreignKey)
        {
            if (foreignKey == null)
            {
                throw new ArgumentNullException("foreignKey");
            }

            if (string.IsNullOrEmpty(foreignKey.ReferencedTable))
            {
                throw new ArgumentException("外键必须给被引用表名 ReferencedTable。", "foreignKey");
            }

            if (foreignKey.Columns == null || foreignKey.Columns.Count == 0)
            {
                throw new ArgumentException("外键 " + foreignKey.Name + " 至少要有一列。", "foreignKey");
            }

            if (foreignKey.ReferencedColumns == null || foreignKey.ReferencedColumns.Count == 0)
            {
                throw new ArgumentException("外键必须给被引用列 ReferencedColumns。", "foreignKey");
            }

            if (foreignKey.Columns.Count != foreignKey.ReferencedColumns.Count)
            {
                throw new ArgumentException(
                    "外键两端的列数必须相同（本表 " + foreignKey.Columns.Count
                    + " 列 / 被引用表 " + foreignKey.ReferencedColumns.Count + " 列）。",
                    "foreignKey");
            }

            // 枚举可以强转成任意整数：OnDelete = (DdlReferentialAction)9 在渲染时
            //   两个 if 都不成立 ⇒ 语句里什么都不写，静默退化成 NO ACTION（D377）。
            ValidateReferentialAction(foreignKey.OnDelete, "OnDelete");
            ValidateReferentialAction(foreignKey.OnUpdate, "OnUpdate");
            ValidateForeignKeyDeferral(foreignKey.Deferral);
        }

        /// <summary>
        /// 校验外键的 <see cref="DdlForeignKey.Deferral"/>（D389）。强转出来的非法枚举值
        /// 不能被当成 Immediate / Deferred 渲染（那会让「我传错了」变成「它配错了」）。
        /// </summary>
        private static void ValidateForeignKeyDeferral(DdlConstraintDeferral deferral)
        {
            if (deferral == DdlConstraintDeferral.Default
                || deferral == DdlConstraintDeferral.Immediate
                || deferral == DdlConstraintDeferral.Deferred)
            {
                return;
            }

            throw new ArgumentException(
                "外键的 Deferral 只支持 Default / Immediate / Deferred（收到 "
                + (int)deferral + "）。非法值不会被渲染 —— 那等于静默降级成即时检查。",
                "foreignKey");
        }

        /// <summary>
        /// 外键延迟属性子句（D389）：PostgreSQL / Oracle / SQLite 的文本完全一致，收在这一份。
        /// <para>
        /// <b>不带 <c>NOT DEFERRABLE</c> 分支</b>：默认不写子句即「不可延迟」（三家探针实测），
        /// 多写反而是噪音。<see cref="DdlConstraintDeferral.Default"/> 返回空串。
        /// </para>
        /// <para>
        /// <b>不是校验的空壳</b>：非法枚举值在这里抛 <see cref="ArgumentException"/>，
        /// 直接调方言渲染器（不走 builder）也拦得住。调用方把它接在
        /// <c>ON DELETE</c> / <c>ON UPDATE</c> 之后 —— 三家语法都允许这个顺序（探针实测）。
        /// </para>
        /// </summary>
        public static string RenderForeignKeyDeferral(DdlConstraintDeferral deferral)
        {
            ValidateForeignKeyDeferral(deferral);
            if (deferral == DdlConstraintDeferral.Deferred)
            {
                return " DEFERRABLE INITIALLY DEFERRED";
            }

            if (deferral == DdlConstraintDeferral.Immediate)
            {
                return " DEFERRABLE INITIALLY IMMEDIATE";
            }

            return string.Empty;
        }

        /// <summary>
        /// SQL Server / MySQL 的延迟属性<b>构建期否决</b>（D389）。
        /// <para>
        /// 两家语法里都没有 <c>DEFERRABLE</c>（真库探针 2026-12-16：SS 102 / MySQL 1064），
        /// 所以非 <see cref="DdlConstraintDeferral.Default"/> 必须抛 <c>DDL.DEFERRABLE</c> ——
        /// 不能静默丢掉子句：丢掉会得到「每条语句末立即检查」的约束，调用方却以为提交时才校验。
        /// </para>
        /// </summary>
        public static void RequireNoForeignKeyDeferral(
            DdlConstraintDeferral deferral, string dialectName, string message)
        {
            ValidateForeignKeyDeferral(deferral);
            if (deferral == DdlConstraintDeferral.Default)
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(message, "DDL.DEFERRABLE", dialectName, null);
        }

        /// <summary>
        /// 引用动作必须是枚举里真有的三个值之一（D377）。
        /// <para>
        /// <b>为什么值得单独拦</b>：渲染是按「等于 Cascade / 等于 SetNull 就写，否则不写」做的，
        /// 非法值走的是「不写」那条路 —— 语法完全合法，语义悄悄从 <c>CASCADE</c> 变成 <c>NO ACTION</c>。
        /// 这种降级不会报错，只会让删父行时子行留下来。
        /// </para>
        /// </summary>
        private static void ValidateReferentialAction(DdlReferentialAction action, string paramName)
        {
            if (action == DdlReferentialAction.None
                || action == DdlReferentialAction.Cascade
                || action == DdlReferentialAction.SetNull)
            {
                return;
            }

            throw new ArgumentException(
                "外键的 " + paramName + " 只支持 None / Cascade / SetNull（收到 "
                + (int)action + "）。非法值不会被渲染 —— 那等于静默降级成 NO ACTION。",
                "foreignKey");
        }

        /// <summary>
        /// 校验 schema 名（D387）：非空、非空白、<b>不带 <c>.</c></b>。
        /// <para>
        /// 为什么与数据库名分开两个入口：判据完全一样，但报文里的「这是什么」不同 ——
        /// 写错时报文必须一眼看出是 schema 名还是库名。真正的判据仍只有一份
        /// （<see cref="ValidateServerObjectName"/>）。
        /// </para>
        /// </summary>
        /// <param name="name">schema 名。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        public static void ValidateSchemaName(string name, string paramName = "name")
        {
            ValidateServerObjectName(name, "schema", paramName);
        }

        /// <summary>校验数据库名（D387）：判据与 <see cref="ValidateSchemaName"/> 同一份。</summary>
        /// <param name="name">库名。</param>
        /// <param name="paramName">调用方参数名，用于 <see cref="ArgumentException"/> 的 ParamName。</param>
        public static void ValidateDatabaseName(string name, string paramName = "name")
        {
            ValidateServerObjectName(name, "数据库", paramName);
        }

        /// <summary>
        /// schema / 数据库名的形式判据（D387 的唯一一份）。
        /// <para>
        /// <b>为什么拦 <c>.</c></b>：这两个名字是<b>单个标识符</b>，不是「服务器.库」的限定名。
        /// 放行后会被引用成 <c>"a.b"</c> 这种「一个名字里带点」的对象 ——
        /// 数据库报的是「不存在」，排查时人会一直盯着连接串 / schema 看。
        /// </para>
        /// <para>
        /// <b>只拦空白，不拦长度</b>：SQL Server 128 / PostgreSQL 63 / MySQL 64 / Oracle 128
        /// 各家不同，且都是执行期报错；本库不替它们猜一个统一上限（与约束名长度同一处理）。
        /// </para>
        /// </summary>
        /// <param name="name">待校验的名字。</param>
        /// <param name="kind">「schema」或「数据库」（只用于报文）。</param>
        /// <param name="paramName">调用方参数名。</param>
        private static void ValidateServerObjectName(string name, string kind, string paramName)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException(kind + " 名不能为空。", paramName);
            }

            if (name.Trim().Length == 0)
            {
                throw new ArgumentException(kind + " 名不能是空白字符串。", paramName);
            }

            if (name.IndexOf('.') >= 0)
            {
                throw new ArgumentException(
                    kind + " 名不能包含 '.'（" + name + "）。它是裸名（单个标识符），"
                    + "不是「服务器.库」的限定名 —— 带点的名字会被整体引用成一个对象。",
                    paramName);
            }
        }

        /// <summary>
        /// 校验建序列定义（D384）。<b>只管与方言无关的定义错误</b>；
        /// 方言专属下限（Oracle 的 <c>CACHE ≥ 2</c>）写在该方言渲染器里 ——
        /// 写在两处就会出现「一处改了另一处没改」。
        /// </summary>
        /// <param name="sequence">序列定义。</param>
        public static void ValidateSequence(DdlSequence sequence)
        {
            if (sequence == null)
            {
                throw new ArgumentNullException("sequence");
            }

            if (string.IsNullOrEmpty(sequence.Name))
            {
                throw new ArgumentException("DDL 序列名不能为空。", "sequence");
            }

            if (sequence.IncrementBy == 0)
            {
                throw new ArgumentException(
                    "序列 \"" + sequence.Name + "\" 的 IncrementBy 不能为 0"
                    + "（步长 0 不是「不递增」，三家都判非法定义）。",
                    "sequence");
            }

            if (sequence.MinValue.HasValue && sequence.MaxValue.HasValue
                && sequence.MinValue.Value > sequence.MaxValue.Value)
            {
                throw new ArgumentException(
                    "序列 \"" + sequence.Name + "\" 的 MinValue (" + sequence.MinValue.Value
                    + ") 大于 MaxValue (" + sequence.MaxValue.Value + ")。",
                    "sequence");
            }

            if (sequence.Cache.HasValue && sequence.Cache.Value < 1)
            {
                throw new ArgumentException(
                    "序列 \"" + sequence.Name + "\" 的 Cache 必须 ≥ 1（收到 "
                    + sequence.Cache.Value + "）；不指定缓存就把 Cache 留空。"
                    + "三家实测都拒 CACHE 0。",
                    "sequence");
            }

            if (sequence.StartWith.HasValue && sequence.MinValue.HasValue
                && sequence.StartWith.Value < sequence.MinValue.Value)
            {
                throw new ArgumentException(
                    "序列 \"" + sequence.Name + "\" 的 StartWith (" + sequence.StartWith.Value
                    + ") 小于 MinValue (" + sequence.MinValue.Value + ")。",
                    "sequence");
            }

            if (sequence.StartWith.HasValue && sequence.MaxValue.HasValue
                && sequence.StartWith.Value > sequence.MaxValue.Value)
            {
                throw new ArgumentException(
                    "序列 \"" + sequence.Name + "\" 的 StartWith (" + sequence.StartWith.Value
                    + ") 大于 MaxValue (" + sequence.MaxValue.Value + ")。",
                    "sequence");
            }
        }

        /// <summary>
        /// 校验改序列定义（D384）。<b>至少给一项</b> —— 一项都不给的
        /// <c>ALTER SEQUENCE</c> 在 SS 是语法错、在 PG 与 Oracle 是空操作，
        /// 三种结局都不该由调用方在运行期发现。
        /// </summary>
        /// <param name="alter">改序列定义。</param>
        public static void ValidateSequenceAlter(DdlSequenceAlter alter)
        {
            if (alter == null)
            {
                throw new ArgumentNullException("alter");
            }

            if (string.IsNullOrEmpty(alter.Name))
            {
                throw new ArgumentException("DDL 序列名不能为空。", "alter");
            }

            if (!alter.RestartWith.HasValue && !alter.IncrementBy.HasValue && !alter.Cache.HasValue)
            {
                throw new ArgumentException(
                    "改序列 \"" + alter.Name + "\" 至少要给 RestartWith / IncrementBy / Cache 之一。",
                    "alter");
            }

            if (alter.IncrementBy == 0)
            {
                throw new ArgumentException(
                    "序列 \"" + alter.Name + "\" 的 IncrementBy 不能为 0。",
                    "alter");
            }

            if (alter.Cache.HasValue && alter.Cache.Value < 1)
            {
                throw new ArgumentException(
                    "序列 \"" + alter.Name + "\" 的 Cache 必须 ≥ 1（收到 "
                    + alter.Cache.Value + "）。",
                    "alter");
            }
        }

        // ───────────────── 加列位置 / 转换表达式 / CTAS 的 SELECT（D386） ─────────────────

        /// <summary>
        /// 校验加列位置（D386）：<see cref="DdlColumn.First"/> 与
        /// <see cref="DdlColumn.AfterColumn"/> 互斥，且被参照的列必须是合法标识符、不能是自己。
        /// <para>
        /// 只做<b>形状</b>校验；"这一家有没有位置语法"由方言自己判
        /// （<see cref="ColumnFeatureGuard.ValidatePosition"/>）。
        /// </para>
        /// </summary>
        /// <param name="column">列定义。</param>
        public static void ValidateColumnPosition(DdlColumn column)
        {
            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            if (column.First && !string.IsNullOrEmpty(column.AfterColumn))
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 同时给了 First = true 与 AfterColumn = \""
                    + column.AfterColumn + "\"。两者互斥：要么放最前，要么放在某一列之后。",
                    "column");
            }

            if (string.IsNullOrEmpty(column.AfterColumn))
            {
                return;
            }

            if (!IsIdentifier(column.AfterColumn))
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 的 AfterColumn = \"" + column.AfterColumn
                    + "\" 不是合法标识符（只接受裸列名，不要带引用符 / schema 前缀）。",
                    "column");
            }

            if (string.Equals(column.AfterColumn, column.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 的 AfterColumn 指向它自己。",
                    "column");
            }
        }

        /// <summary>
        /// 该操作不接受加列位置：建表（顺序就是声明顺序）与改列（位置不在 ALTER COLUMN 里）。
        /// </summary>
        /// <param name="column">列定义。</param>
        /// <param name="operation">操作名（报文用，如「建表」「改列」）。</param>
        public static void RejectColumnPosition(DdlColumn column, string operation)
        {
            if (column != null && (column.First || !string.IsNullOrEmpty(column.AfterColumn)))
            {
                throw new WaahDBL.NotSupportedException(
                    operation + "不接受列位置（列 \"" + column.Name + "\" 给了 First / AfterColumn）。"
                    + "位置只在「加列」时有意义：建表时的列顺序就是声明顺序，改列更没有位置可放。",
                    "DDL.COLUMN POSITION",
                    null,
                    null);
            }
        }

        /// <summary>
        /// 校验改类型用的转换表达式：给了就必须不是空白（空白等于「先声明要用、又不给表达式」）。
        /// </summary>
        /// <param name="column">列定义。</param>
        public static void ValidateConvertUsing(DdlColumn column)
        {
            if (column == null)
            {
                throw new ArgumentNullException("column");
            }

            if (column.ConvertUsing != null && column.ConvertUsing.Trim().Length == 0)
            {
                throw new ArgumentException(
                    "列 \"" + column.Name + "\" 的 ConvertUsing 是空白。要么给完整的转换表达式"
                    + "（如 c::int），要么留 null。",
                    "column");
            }
        }

        /// <summary>
        /// 该操作不接受转换表达式（建表 / 加列：那里没有"从旧类型转过来"这回事）。
        /// </summary>
        /// <param name="column">列定义。</param>
        /// <param name="operation">操作名（报文用）。</param>
        public static void RejectConvertUsing(DdlColumn column, string operation)
        {
            if (column != null && !string.IsNullOrEmpty(column.ConvertUsing))
            {
                throw new WaahDBL.NotSupportedException(
                    operation + "不接受 ConvertUsing（列 \"" + column.Name + "\" 给了转换表达式）。"
                    + "它只在「改列类型」时有意义 —— 建表 / 加列时列还没有旧值可转。",
                    "DDL.UNSUPPORTED",
                    null,
                    null);
            }
        }

        /// <summary>
        /// 校验 CTAS 的 SELECT 文本（D386）：<b>只接受单条 SELECT</b>。
        /// <para>
        /// 三条规则：去掉首尾空白与<b>结尾分号</b>（Oracle 不接受结尾分号，
        /// 而其余四家接受，留着就会让同一份声明在 Oracle 上失败）；拒绝空文本；
        /// 拒绝文本里还有分号（那意味着两条语句 —— 第二条会被引擎静默丢掉或直接执行，
        /// 两种结局都不该静默）。字符串字面量里带分号的情况请改用 <c>db.Ado</c>。
        /// </para>
        /// </summary>
        /// <param name="selectSql">SELECT 文本。</param>
        /// <returns>规范化后的 SELECT 文本（去掉了结尾分号）。</returns>
        public static string ValidateSelectSql(string selectSql)
        {
            if (selectSql == null)
            {
                throw new ArgumentNullException("selectSql");
            }

            string sql = selectSql.Trim();
            while (sql.Length > 0 && sql[sql.Length - 1] == ';')
            {
                sql = sql.Substring(0, sql.Length - 1).TrimEnd();
            }

            if (sql.Length == 0)
            {
                throw new ArgumentException("CTAS 的 SELECT 不能为空。", "selectSql");
            }

            if (sql.IndexOf(';') >= 0)
            {
                throw new ArgumentException(
                    "CTAS 的 SELECT 只接受单条语句，文本里还有分号。"
                    + "两条语句不会被本库拆开发送；字符串字面量里带分号的情况请改用 db.Ado。",
                    "selectSql");
            }

            return sql;
        }
    }
}

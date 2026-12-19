using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// <b>表结构读取</b>（D365）：<c>db.Ddl.GetTable&lt;T&gt;()</c> / <c>GetTables(…)</c> /
    /// <c>GetAllTables()</c> / <c>GetAllViews()</c>。
    /// <para>
    /// 与建表共用 <see cref="DdlApi"/>，但<b>不发 DDL</b>：只发方言目录查询（<c>SELECT</c>），
    /// 因此<b>不受事务守卫约束</b> —— MySQL / Oracle 的事务内也可以读结构。
    /// </para>
    /// <para>
    /// <b>条件</b>：表名（一个或多个）、实体类型、全部表、全部视图；表名与视图名混在一起查时
    /// 按「表 + 视图」一起找（只按名字，不按种类）。
    /// </para>
    /// <para>
    /// <b>返回的是数据字典里的物理名</b>：折叠方言（Oracle / SQLite 的
    /// <c>CollapseSchemaIntoTablename</c>）下 <c>schema</c> 并进表名，实体里的
    /// <c>schema + table</c> 会先折成 <c>schema_table</c> 再查。结果不会为了「像实体名」而拆回两段。
    /// </para>
    /// </summary>
    public sealed partial class DdlApi
    {
        private const int MaxNamesPerQuery = 500;

        // ───────────────────────── 按名字 ─────────────────────────

        /// <summary>按名字读一个或多个表 / 视图的结构。</summary>
        /// <param name="names">表名（裸名，1 个或多个；不限定 schema）。</param>
        /// <returns>按请求顺序返回的表定义；任一名字不存在则抛。</returns>
        /// <exception cref="ArgumentException">名字为空。</exception>
        /// <exception cref="InvalidOperationException">有名字在库里不存在。</exception>
        public IList<TableDefinition> GetTables(params string[] names)
        {
            return GetTablesIn(null, names);
        }

        /// <summary>按 <b>schema + 名字</b> 读一个或多个表 / 视图的结构。</summary>
        /// <param name="schema">schema / 库名；null = 当前默认 schema。</param>
        /// <param name="names">表名（裸名，1 个或多个）。</param>
        /// <returns>按请求顺序返回的表定义；任一名字不存在则抛。</returns>
        public IList<TableDefinition> GetTablesIn(string schema, params string[] names)
        {
            if (names == null || names.Length == 0)
            {
                throw new ArgumentException(
                    "至少要给一个表名；“全部表”请用 GetAllTables()，“全部视图”请用 GetAllViews()。",
                    "names");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            List<string> physical = FoldNames(schema, names);
            return ReadNamedDefinitions(dialect, FoldSchema(schema), physical);
        }

        /// <summary>按实体类型读一个或多个表 / 视图的结构（<b>只读视图实体也可以</b>）。</summary>
        /// <param name="entityTypes">带 <c>[Table]</c> 的实体类型。</param>
        /// <returns>按参数顺序返回的表定义；任一实体映射的表不存在则抛。</returns>
        public IList<TableDefinition> GetTablesForEntities(IEnumerable<Type> entityTypes)
        {
            if (entityTypes == null)
            {
                throw new ArgumentNullException("entityTypes");
            }

            List<LookupTarget> targets = new List<LookupTarget>();
            foreach (Type type in entityTypes)
            {
                targets.Add(ResolveEntityTarget(type));
            }

            if (targets.Count == 0)
            {
                throw new ArgumentException("至少要给一个实体类型。", "entityTypes");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            return ReadEntityDefinitions(dialect, targets, true);
        }

        // ───────────────────────── 按单个实体 / 名字 ─────────────────────────

        /// <summary>按实体类型读表结构；实体映射的表不存在时抛。</summary>
        /// <typeparam name="T">带 <c>[Table]</c> 的实体（<c>ReadOnly</c> 视图也可以）。</typeparam>
        /// <returns>表定义。</returns>
        public TableDefinition GetTable<T>() where T : class
        {
            LookupTarget target = ResolveEntityTarget(typeof(T));
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            List<TableDefinition> definitions = ReadEntityDefinitions(
                dialect, new List<LookupTarget> { target }, false);

            if (definitions.Count == 0)
            {
                throw TableMissing(target);
            }

            return definitions[0];
        }

        /// <summary>按名字读一张表 / 一个视图的结构；不存在时抛。</summary>
        /// <param name="name">表名（裸名）。</param>
        /// <param name="schema">schema / 库名；null = 当前默认 schema。</param>
        /// <returns>表定义。</returns>
        public TableDefinition GetTable(string name, string schema = null)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("DDL 表名不能为空。", "name");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            LookupTarget target = FoldTarget(schema, name);
            List<TableDefinition> definitions = ReadEntityDefinitions(
                dialect, new List<LookupTarget> { target }, false);

            if (definitions.Count == 0)
            {
                throw TableMissing(target);
            }

            return definitions[0];
        }

        // ───────────────────────── 全部表 / 视图 ─────────────────────────

        /// <summary>读当前默认 schema 下的全部<b>表</b>（不含视图），按 schema + 表名排序。</summary>
        public IList<TableDefinition> GetAllTables()
        {
            return GetAllTablesIn(null);
        }

        /// <summary>读指定 schema 下全部<b>表</b>（不含视图），按 schema + 表名排序。</summary>
        /// <param name="schema">schema / 库名；null = 当前默认 schema。</param>
        public IList<TableDefinition> GetAllTables(string schema)
        {
            return GetAllTablesIn(schema);
        }

        /// <summary>读当前默认 schema 下的全部<b>视图</b>，按 schema + 视图名排序。</summary>
        public IList<TableDefinition> GetAllViews()
        {
            return GetAllViewsIn(null);
        }

        /// <summary>读指定 schema 下全部<b>视图</b>，按 schema + 视图名排序。</summary>
        /// <param name="schema">schema / 库名；null = 当前默认 schema。</param>
        public IList<TableDefinition> GetAllViews(string schema)
        {
            return GetAllViewsIn(schema);
        }

        // ───────────────────────── 异步 ─────────────────────────

        /// <summary><see cref="GetTables(string[])"/> 的异步版。</summary>
        public Task<IList<TableDefinition>> GetTablesAsync(
            params string[] names)
        {
            return GetTablesAsync(names, CancellationToken.None);
        }

        /// <summary><see cref="GetTables(string[])"/> 的异步版（可取消）。</summary>
        public async Task<IList<TableDefinition>> GetTablesAsync(
            string[] names, CancellationToken cancellationToken)
        {
            return await GetTablesInAsync(null, names, cancellationToken).ConfigureAwait(false);
        }

        /// <summary><see cref="GetTablesIn(string, string[])"/> 的异步版。</summary>
        public Task<IList<TableDefinition>> GetTablesInAsync(
            string schema, params string[] names)
        {
            return GetTablesInAsync(schema, names, CancellationToken.None);
        }

        /// <summary><see cref="GetTablesIn(string, string[])"/> 的异步版（可取消）。</summary>
        public async Task<IList<TableDefinition>> GetTablesInAsync(
            string schema, string[] names, CancellationToken cancellationToken)
        {
            if (names == null || names.Length == 0)
            {
                throw new ArgumentException(
                    "至少要给一个表名；“全部表”请用 GetAllTablesAsync()，“全部视图”请用 GetAllViewsAsync()。",
                    "names");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            List<string> physical = FoldNames(schema, names);
            List<TableDefinition> definitions = await ReadDefinitionsAsync(
                dialect, FoldSchema(schema), physical, true, true, cancellationToken).ConfigureAwait(false);

            return VerifyAndOrder(definitions, physical);
        }

        /// <summary><see cref="GetTablesForEntities(IEnumerable{Type})"/> 的异步版。</summary>
        public async Task<IList<TableDefinition>> GetTablesForEntitiesAsync(
            IEnumerable<Type> entityTypes, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (entityTypes == null)
            {
                throw new ArgumentNullException("entityTypes");
            }

            List<LookupTarget> targets = new List<LookupTarget>();
            foreach (Type type in entityTypes)
            {
                targets.Add(ResolveEntityTarget(type));
            }

            if (targets.Count == 0)
            {
                throw new ArgumentException("至少要给一个实体类型。", "entityTypes");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            return await ReadEntityDefinitionsAsync(dialect, targets, true, cancellationToken).ConfigureAwait(false);
        }

        /// <summary><see cref="GetTable{T}()"/> 的异步版。</summary>
        public async Task<TableDefinition> GetTableAsync<T>(
            CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            LookupTarget target = ResolveEntityTarget(typeof(T));
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            List<TableDefinition> definitions = await ReadEntityDefinitionsAsync(
                dialect, new List<LookupTarget> { target }, false, cancellationToken).ConfigureAwait(false);

            if (definitions.Count == 0)
            {
                throw TableMissing(target);
            }

            return definitions[0];
        }

        /// <summary><see cref="GetTable(string, string)"/> 的异步版。</summary>
        public async Task<TableDefinition> GetTableAsync(
            string name, string schema = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("DDL 表名不能为空。", "name");
            }

            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            LookupTarget target = FoldTarget(schema, name);
            List<TableDefinition> definitions = await ReadEntityDefinitionsAsync(
                dialect, new List<LookupTarget> { target }, false, cancellationToken).ConfigureAwait(false);

            if (definitions.Count == 0)
            {
                throw TableMissing(target);
            }

            return definitions[0];
        }

        /// <summary><see cref="GetAllTables()"/> 的异步版。</summary>
        public Task<IList<TableDefinition>> GetAllTablesAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return GetAllTablesAsync(null, cancellationToken);
        }

        /// <summary><see cref="GetAllTables(string)"/> 的异步版。</summary>
        public async Task<IList<TableDefinition>> GetAllTablesAsync(
            string schema, CancellationToken cancellationToken = default(CancellationToken))
        {
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            EnsureAllBySchemaSupported(schema, "GetAllTables");
            List<TableDefinition> definitions = await ReadDefinitionsAsync(
                dialect, schema, null, true, false, cancellationToken).ConfigureAwait(false);
            return SortDefinitions(definitions);
        }

        /// <summary><see cref="GetAllViews()"/> 的异步版。</summary>
        public Task<IList<TableDefinition>> GetAllViewsAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return GetAllViewsAsync(null, cancellationToken);
        }

        /// <summary><see cref="GetAllViews(string)"/> 的异步版。</summary>
        public async Task<IList<TableDefinition>> GetAllViewsAsync(
            string schema, CancellationToken cancellationToken = default(CancellationToken))
        {
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            EnsureAllBySchemaSupported(schema, "GetAllViews");
            List<TableDefinition> definitions = await ReadDefinitionsAsync(
                dialect, schema, null, false, true, cancellationToken).ConfigureAwait(false);
            return SortDefinitions(definitions);
        }

        // ───────────────────────── 组装入口 ─────────────────────────

        private IList<TableDefinition> GetAllTablesIn(string schema)
        {
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            EnsureAllBySchemaSupported(schema, "GetAllTables");
            List<TableDefinition> definitions = ReadDefinitions(dialect, schema, null, true, false);
            return SortDefinitions(definitions);
        }

        private IList<TableDefinition> GetAllViewsIn(string schema)
        {
            IDdlIntrospectionDialect dialect = ResolveIntrospection();
            EnsureAllBySchemaSupported(schema, "GetAllViews");
            List<TableDefinition> definitions = ReadDefinitions(dialect, schema, null, false, true);
            return SortDefinitions(definitions);
        }

        private List<TableDefinition> ReadNamedDefinitions(
            IDdlIntrospectionDialect dialect, string physicalSchema, List<string> physicalNames)
        {
            List<TableDefinition> definitions = ReadDefinitions(
                dialect, physicalSchema, physicalNames, true, true);
            return VerifyAndOrder(definitions, physicalNames);
        }

        /// <summary>按实体目标批量读，并把结果按<b>参数顺序</b>返回。</summary>
        private List<TableDefinition> ReadEntityDefinitions(
            IDdlIntrospectionDialect dialect, List<LookupTarget> targets, bool verifyAll)
        {
            List<TableDefinition> all = ReadTargets(dialect, targets, true);
            return VerifyAndOrderTargets(all, targets, verifyAll);
        }

        private async Task<List<TableDefinition>> ReadEntityDefinitionsAsync(
            IDdlIntrospectionDialect dialect, List<LookupTarget> targets, bool verifyAll,
            CancellationToken cancellationToken)
        {
            List<TableDefinition> all = await ReadTargetsAsync(
                dialect, targets, true, cancellationToken).ConfigureAwait(false);
            return VerifyAndOrderTargets(all, targets, verifyAll);
        }

        /// <summary>把实体目标按物理 schema 分组，逐组查（折叠方言下物理 schema 恒为 null）。</summary>
        private List<TableDefinition> ReadTargets(
            IDdlIntrospectionDialect dialect, List<LookupTarget> targets, bool includeViews)
        {
            List<TableDefinition> result = new List<TableDefinition>();
            List<SchemaGroup> groups = GroupTargets(targets);
            for (int i = 0; i < groups.Count; i++)
            {
                result.AddRange(ReadDefinitions(
                    dialect, groups[i].Schema, groups[i].Names, true, includeViews));
            }

            return result;
        }

        private async Task<List<TableDefinition>> ReadTargetsAsync(
            IDdlIntrospectionDialect dialect, List<LookupTarget> targets, bool includeViews,
            CancellationToken cancellationToken)
        {
            List<TableDefinition> result = new List<TableDefinition>();
            List<SchemaGroup> groups = GroupTargets(targets);
            for (int i = 0; i < groups.Count; i++)
            {
                result.AddRange(await ReadDefinitionsAsync(
                    dialect, groups[i].Schema, groups[i].Names, true, includeViews, cancellationToken)
                    .ConfigureAwait(false));
            }

            return result;
        }

        // ───────────────────────── 查询执行 + 归并 ─────────────────────────

        private List<TableDefinition> ReadDefinitions(
            IDdlIntrospectionDialect dialect, string physicalSchema, List<string> physicalNames,
            bool includeTables, bool includeViews)
        {
            List<RawColumnRow> rows = new List<RawColumnRow>();
            List<RawConstraintRow> constraints = new List<RawConstraintRow>();
            List<RawForeignKeyRow> foreignKeys = new List<RawForeignKeyRow>();
            List<RawCheckRow> checks = new List<RawCheckRow>();
            bool readChecks = dialect.ReadsCheckConstraints;

            if (physicalNames == null)
            {
                rows.AddRange(ReadTableRows(
                    dialect.RenderTableQuery(physicalSchema, null, includeTables, includeViews)));
                constraints.AddRange(ReadConstraintRows(
                    dialect.RenderConstraintQuery(physicalSchema, null, includeTables, includeViews)));
                foreignKeys.AddRange(ReadForeignKeyRows(
                    dialect.RenderForeignKeyQuery(physicalSchema, null, includeTables, includeViews)));

                if (readChecks)
                {
                    checks.AddRange(ReadCheckRows(
                        dialect.RenderCheckQuery(physicalSchema, null, includeTables, includeViews)));
                }
            }
            else
            {
                for (int offset = 0; offset < physicalNames.Count; offset += MaxNamesPerQuery)
                {
                    List<string> chunk = Slice(physicalNames, offset, MaxNamesPerQuery);
                    rows.AddRange(ReadTableRows(
                        dialect.RenderTableQuery(physicalSchema, chunk, includeTables, includeViews)));
                    constraints.AddRange(ReadConstraintRows(
                        dialect.RenderConstraintQuery(physicalSchema, chunk, includeTables, includeViews)));
                    foreignKeys.AddRange(ReadForeignKeyRows(
                        dialect.RenderForeignKeyQuery(physicalSchema, chunk, includeTables, includeViews)));

                    if (readChecks)
                    {
                        checks.AddRange(ReadCheckRows(
                            dialect.RenderCheckQuery(physicalSchema, chunk, includeTables, includeViews)));
                    }
                }
            }

            return BuildDefinitions(rows, constraints, foreignKeys, checks);
        }

        private async Task<List<TableDefinition>> ReadDefinitionsAsync(
            IDdlIntrospectionDialect dialect, string physicalSchema, List<string> physicalNames,
            bool includeTables, bool includeViews, CancellationToken cancellationToken)
        {
            List<RawColumnRow> rows = new List<RawColumnRow>();
            List<RawConstraintRow> constraints = new List<RawConstraintRow>();
            List<RawForeignKeyRow> foreignKeys = new List<RawForeignKeyRow>();
            List<RawCheckRow> checks = new List<RawCheckRow>();
            bool readChecks = dialect.ReadsCheckConstraints;

            if (physicalNames == null)
            {
                rows.AddRange(await ReadTableRowsAsync(
                    dialect.RenderTableQuery(physicalSchema, null, includeTables, includeViews),
                    cancellationToken).ConfigureAwait(false));
                constraints.AddRange(await ReadConstraintRowsAsync(
                    dialect.RenderConstraintQuery(physicalSchema, null, includeTables, includeViews),
                    cancellationToken).ConfigureAwait(false));
                foreignKeys.AddRange(await ReadForeignKeyRowsAsync(
                    dialect.RenderForeignKeyQuery(physicalSchema, null, includeTables, includeViews),
                    cancellationToken).ConfigureAwait(false));

                if (readChecks)
                {
                    checks.AddRange(await ReadCheckRowsAsync(
                        dialect.RenderCheckQuery(physicalSchema, null, includeTables, includeViews),
                        cancellationToken).ConfigureAwait(false));
                }
            }
            else
            {
                for (int offset = 0; offset < physicalNames.Count; offset += MaxNamesPerQuery)
                {
                    List<string> chunk = Slice(physicalNames, offset, MaxNamesPerQuery);
                    rows.AddRange(await ReadTableRowsAsync(
                        dialect.RenderTableQuery(physicalSchema, chunk, includeTables, includeViews),
                        cancellationToken).ConfigureAwait(false));
                    constraints.AddRange(await ReadConstraintRowsAsync(
                        dialect.RenderConstraintQuery(physicalSchema, chunk, includeTables, includeViews),
                        cancellationToken).ConfigureAwait(false));
                    foreignKeys.AddRange(await ReadForeignKeyRowsAsync(
                        dialect.RenderForeignKeyQuery(physicalSchema, chunk, includeTables, includeViews),
                        cancellationToken).ConfigureAwait(false));

                    if (readChecks)
                    {
                        checks.AddRange(await ReadCheckRowsAsync(
                            dialect.RenderCheckQuery(physicalSchema, chunk, includeTables, includeViews),
                            cancellationToken).ConfigureAwait(false));
                    }
                }
            }

            return BuildDefinitions(rows, constraints, foreignKeys, checks);
        }

        private List<RawColumnRow> ReadTableRows(DdlIntrospectionPlan plan)
        {
            List<RawColumnRow> rows = new List<RawColumnRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oIsView = RequireOrdinal(reader, "is_view");
                int oTableComment = RequireOrdinal(reader, "table_comment");
                int oColumn = RequireOrdinal(reader, "column_name");
                int oOrdinal = RequireOrdinal(reader, "ordinal");
                int oTypeName = RequireOrdinal(reader, "type_name");
                int oDataType = RequireOrdinal(reader, "data_type");
                int oLength = RequireOrdinal(reader, "length");
                int oPrecision = RequireOrdinal(reader, "precision");
                int oScale = RequireOrdinal(reader, "scale");
                int oNullable = RequireOrdinal(reader, "is_nullable");
                int oIdentity = RequireOrdinal(reader, "is_identity");
                int oDefault = RequireOrdinal(reader, "default_value");
                int oColumnComment = RequireOrdinal(reader, "column_comment");

                while (reader.Read())
                {
                    RawColumnRow row = new RawColumnRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.IsView = GetBoolean(reader, oIsView);
                    row.TableComment = EmptyToNull(GetString(reader, oTableComment));
                    row.Column = GetString(reader, oColumn);
                    row.Ordinal = GetInt32(reader, oOrdinal);
                    row.TypeName = GetString(reader, oTypeName);
                    row.DataType = GetString(reader, oDataType);
                    row.Length = GetNullableInt32(reader, oLength);
                    row.Precision = GetNullableInt32(reader, oPrecision);
                    row.Scale = GetNullableInt32(reader, oScale);
                    row.IsNullable = GetBoolean(reader, oNullable);
                    row.IsIdentity = GetBoolean(reader, oIdentity);
                    row.DefaultValue = GetString(reader, oDefault);
                    row.Comment = EmptyToNull(GetString(reader, oColumnComment));
                    rows.Add(row);
                }
            }

            return rows;
        }

        private async Task<List<RawColumnRow>> ReadTableRowsAsync(
            DdlIntrospectionPlan plan, CancellationToken cancellationToken)
        {
            List<RawColumnRow> rows = new List<RawColumnRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters).ConfigureAwait(false))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oIsView = RequireOrdinal(reader, "is_view");
                int oTableComment = RequireOrdinal(reader, "table_comment");
                int oColumn = RequireOrdinal(reader, "column_name");
                int oOrdinal = RequireOrdinal(reader, "ordinal");
                int oTypeName = RequireOrdinal(reader, "type_name");
                int oDataType = RequireOrdinal(reader, "data_type");
                int oLength = RequireOrdinal(reader, "length");
                int oPrecision = RequireOrdinal(reader, "precision");
                int oScale = RequireOrdinal(reader, "scale");
                int oNullable = RequireOrdinal(reader, "is_nullable");
                int oIdentity = RequireOrdinal(reader, "is_identity");
                int oDefault = RequireOrdinal(reader, "default_value");
                int oColumnComment = RequireOrdinal(reader, "column_comment");

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    RawColumnRow row = new RawColumnRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.IsView = GetBoolean(reader, oIsView);
                    row.TableComment = EmptyToNull(GetString(reader, oTableComment));
                    row.Column = GetString(reader, oColumn);
                    row.Ordinal = GetInt32(reader, oOrdinal);
                    row.TypeName = GetString(reader, oTypeName);
                    row.DataType = GetString(reader, oDataType);
                    row.Length = GetNullableInt32(reader, oLength);
                    row.Precision = GetNullableInt32(reader, oPrecision);
                    row.Scale = GetNullableInt32(reader, oScale);
                    row.IsNullable = GetBoolean(reader, oNullable);
                    row.IsIdentity = GetBoolean(reader, oIdentity);
                    row.DefaultValue = GetString(reader, oDefault);
                    row.Comment = EmptyToNull(GetString(reader, oColumnComment));
                    rows.Add(row);
                }
            }

            return rows;
        }

        private List<RawConstraintRow> ReadConstraintRows(DdlIntrospectionPlan plan)
        {
            List<RawConstraintRow> rows = new List<RawConstraintRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oName = RequireOrdinal(reader, "constraint_name");
                int oType = RequireOrdinal(reader, "constraint_type");
                int oColumn = RequireOrdinal(reader, "column_name");
                int oOrdinal = RequireOrdinal(reader, "ordinal");

                while (reader.Read())
                {
                    RawConstraintRow row = new RawConstraintRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.Name = GetString(reader, oName);
                    row.Type = GetString(reader, oType);
                    row.Column = GetString(reader, oColumn);
                    row.Ordinal = GetInt32(reader, oOrdinal);
                    rows.Add(row);
                }
            }

            return rows;
        }

        private async Task<List<RawConstraintRow>> ReadConstraintRowsAsync(
            DdlIntrospectionPlan plan, CancellationToken cancellationToken)
        {
            List<RawConstraintRow> rows = new List<RawConstraintRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters).ConfigureAwait(false))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oName = RequireOrdinal(reader, "constraint_name");
                int oType = RequireOrdinal(reader, "constraint_type");
                int oColumn = RequireOrdinal(reader, "column_name");
                int oOrdinal = RequireOrdinal(reader, "ordinal");

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    RawConstraintRow row = new RawConstraintRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.Name = GetString(reader, oName);
                    row.Type = GetString(reader, oType);
                    row.Column = GetString(reader, oColumn);
                    row.Ordinal = GetInt32(reader, oOrdinal);
                    rows.Add(row);
                }
            }

            return rows;
        }

        private List<RawForeignKeyRow> ReadForeignKeyRows(DdlIntrospectionPlan plan)
        {
            List<RawForeignKeyRow> rows = new List<RawForeignKeyRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                ForeignKeyOrdinals ordinals = ForeignKeyOrdinals.From(reader);
                while (reader.Read())
                {
                    rows.Add(ReadForeignKeyRow(reader, ordinals));
                }
            }

            return rows;
        }

        private async Task<List<RawForeignKeyRow>> ReadForeignKeyRowsAsync(
            DdlIntrospectionPlan plan, CancellationToken cancellationToken)
        {
            List<RawForeignKeyRow> rows = new List<RawForeignKeyRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters).ConfigureAwait(false))
            {
                ForeignKeyOrdinals ordinals = ForeignKeyOrdinals.From(reader);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(ReadForeignKeyRow(reader, ordinals));
                }
            }

            return rows;
        }

        /// <summary>
        /// 外键结果集的列序号（D377 收口）。<b>同步与异步两条读器共用这一份</b>。
        /// <para>
        /// 为什么值得抽出来：加一列时要动两处，漏一处的表现是「同步读得到、异步是 null」——
        /// 它不会编译失败，只会在一条<b>只测同步</b>的用例里照样绿。共用一份之后
        /// 「列到属性」的映射只有一条路径，变异也只打得到一处。
        /// </para>
        /// </summary>
        private sealed class ForeignKeyOrdinals
        {
            internal int Schema;
            internal int Table;
            internal int Name;
            internal int Column;
            internal int Ordinal;
            internal int RefSchema;
            internal int RefTable;
            internal int RefColumn;
            internal int OnDelete;
            internal int UpdateRule;
            internal int Deferral;

            internal static ForeignKeyOrdinals From(DbDataReader reader)
            {
                ForeignKeyOrdinals ordinals = new ForeignKeyOrdinals();
                ordinals.Schema = RequireOrdinal(reader, "table_schema");
                ordinals.Table = RequireOrdinal(reader, "table_name");
                ordinals.Name = RequireOrdinal(reader, "constraint_name");
                ordinals.Column = RequireOrdinal(reader, "column_name");
                ordinals.Ordinal = RequireOrdinal(reader, "ordinal");
                ordinals.RefSchema = RequireOrdinal(reader, "ref_schema");
                ordinals.RefTable = RequireOrdinal(reader, "ref_table");
                ordinals.RefColumn = RequireOrdinal(reader, "ref_column");
                ordinals.OnDelete = RequireOrdinal(reader, "on_delete");
                ordinals.UpdateRule = RequireOrdinal(reader, "update_rule");
                ordinals.Deferral = RequireOrdinal(reader, "deferral");
                return ordinals;
            }
        }

        /// <summary>把当前行读成一个外键行（列序见 <see cref="ForeignKeyOrdinals"/>）。</summary>
        private static RawForeignKeyRow ReadForeignKeyRow(DbDataReader reader, ForeignKeyOrdinals o)
        {
            RawForeignKeyRow row = new RawForeignKeyRow();
            row.Schema = GetString(reader, o.Schema);
            row.Table = GetString(reader, o.Table);
            row.Name = EmptyToNull(GetString(reader, o.Name));
            row.Column = GetString(reader, o.Column);
            row.Ordinal = GetInt32(reader, o.Ordinal);
            row.RefSchema = GetString(reader, o.RefSchema);
            row.RefTable = GetString(reader, o.RefTable);
            row.RefColumn = GetString(reader, o.RefColumn);
            row.OnDelete = GetString(reader, o.OnDelete);
            row.UpdateRule = GetString(reader, o.UpdateRule);
            row.Deferral = GetString(reader, o.Deferral);
            return row;
        }

        private List<RawCheckRow> ReadCheckRows(DdlIntrospectionPlan plan)
        {
            List<RawCheckRow> rows = new List<RawCheckRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = _context.Ado.ExecuteReader(
                CommandType.Text, plan.Sql, plan.ConfigureCommand, parameters))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oName = RequireOrdinal(reader, "constraint_name");
                int oExpression = RequireOrdinal(reader, "check_expression");

                while (reader.Read())
                {
                    RawCheckRow row = new RawCheckRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.Name = EmptyToNull(GetString(reader, oName));
                    row.Expression = GetString(reader, oExpression);
                    rows.Add(row);
                }
            }

            return rows;
        }

        private async Task<List<RawCheckRow>> ReadCheckRowsAsync(
            DdlIntrospectionPlan plan, CancellationToken cancellationToken)
        {
            List<RawCheckRow> rows = new List<RawCheckRow>();
            ParameterSpec[] parameters = ToArray(plan.Parameters);

            using (DbDataReader reader = await _context.Ado.ExecuteReaderAsync(
                CommandType.Text, plan.Sql, cancellationToken, plan.ConfigureCommand, parameters).ConfigureAwait(false))
            {
                int oSchema = RequireOrdinal(reader, "table_schema");
                int oTable = RequireOrdinal(reader, "table_name");
                int oName = RequireOrdinal(reader, "constraint_name");
                int oExpression = RequireOrdinal(reader, "check_expression");

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    RawCheckRow row = new RawCheckRow();
                    row.Schema = GetString(reader, oSchema);
                    row.Table = GetString(reader, oTable);
                    row.Name = EmptyToNull(GetString(reader, oName));
                    row.Expression = GetString(reader, oExpression);
                    rows.Add(row);
                }
            }

            return rows;
        }

        // ───────────────────────── 归并成 TableDefinition ─────────────────────────

        private static List<TableDefinition> BuildDefinitions(
            List<RawColumnRow> rows, List<RawConstraintRow> constraints,
            List<RawForeignKeyRow> foreignKeys, List<RawCheckRow> checks)
        {
            Dictionary<string, RawTable> tables = new Dictionary<string, RawTable>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();

            for (int i = 0; i < rows.Count; i++)
            {
                RawColumnRow row = rows[i];
                string key = TableKey(row.Schema, row.Table);
                RawTable table;
                if (!tables.TryGetValue(key, out table))
                {
                    table = new RawTable();
                    table.Schema = row.Schema;
                    table.Name = row.Table;
                    table.IsView = row.IsView;
                    table.Comment = row.TableComment;
                    table.Columns = new List<RawColumnRow>();
                    tables.Add(key, table);
                    order.Add(key);
                }

                table.Columns.Add(row);
            }

            Dictionary<string, List<RawConstraintRow>> byTable =
                GroupRowsByTable(constraints, tables);
            Dictionary<string, List<RawForeignKeyRow>> foreignKeysByTable =
                GroupRowsByTable(foreignKeys, tables);
            Dictionary<string, List<RawCheckRow>> checksByTable =
                GroupRowsByTable(checks, tables);

            List<TableDefinition> result = new List<TableDefinition>(order.Count);
            for (int i = 0; i < order.Count; i++)
            {
                string key = order[i];
                RawTable raw = tables[key];

                result.Add(BuildDefinition(
                    raw,
                    Take(byTable, key),
                    Take(foreignKeysByTable, key),
                    Take(checksByTable, key)));
            }

            return result;
        }

        /// <summary>
        /// 按「schema + 表名」把某一类目录行归到各自的表上。
        /// <para>
        /// <b>孤立行一律丢弃</b>（<c>tables</c> 里没有的表）：三条辅助查询与表查询用的是同一批条件，
        /// 出现对不上的行说明目录里的名字不一致 —— 这时<b>不猜归属</b>，否则会给别的表挂上错的外键。
        /// </para>
        /// </summary>
        /// <typeparam name="TRow">目录行类型（都有 schema / 表名）。</typeparam>
        /// <param name="rows">目录行。</param>
        /// <param name="tables">本轮已读到的表（键为 <see cref="TableKey"/>）。</param>
        /// <returns>键为 <see cref="TableKey"/> 的分组。</returns>
        private static Dictionary<string, List<TRow>> GroupRowsByTable<TRow>(
            List<TRow> rows, Dictionary<string, RawTable> tables) where TRow : RawTableScopedRow
        {
            Dictionary<string, List<TRow>> byTable =
                new Dictionary<string, List<TRow>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rows.Count; i++)
            {
                TRow row = rows[i];
                string key = TableKey(row.Schema, row.Table);
                if (!tables.ContainsKey(key))
                {
                    continue;
                }

                List<TRow> list;
                if (!byTable.TryGetValue(key, out list))
                {
                    list = new List<TRow>();
                    byTable.Add(key, list);
                }

                list.Add(row);
            }

            return byTable;
        }

        private static List<TRow> Take<TRow>(
            Dictionary<string, List<TRow>> byTable, string key) where TRow : RawTableScopedRow
        {
            List<TRow> list;
            if (byTable.TryGetValue(key, out list))
            {
                return list;
            }

            return new List<TRow>();
        }

        private static TableDefinition BuildDefinition(
            RawTable raw, List<RawConstraintRow> constraints,
            List<RawForeignKeyRow> foreignKeys, List<RawCheckRow> checks)
        {
            List<string> primaryKey = new List<string>();
            HashSet<string> primarySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> singleUnique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<TableUniqueConstraint> uniqueConstraints = new List<TableUniqueConstraint>();

            Dictionary<string, List<RawConstraintRow>> byName =
                new Dictionary<string, List<RawConstraintRow>>(StringComparer.OrdinalIgnoreCase);
            List<string> nameOrder = new List<string>();
            for (int i = 0; i < constraints.Count; i++)
            {
                RawConstraintRow row = constraints[i];
                string name = row.Name ?? string.Empty;
                List<RawConstraintRow> list;
                if (!byName.TryGetValue(name, out list))
                {
                    list = new List<RawConstraintRow>();
                    byName.Add(name, list);
                    nameOrder.Add(name);
                }

                list.Add(row);
            }

            for (int i = 0; i < nameOrder.Count; i++)
            {
                List<RawConstraintRow> group = byName[nameOrder[i]];
                group.Sort(CompareByOrdinal);
                List<string> constraintColumns = new List<string>(group.Count);
                for (int j = 0; j < group.Count; j++)
                {
                    constraintColumns.Add(group[j].Column);
                }

                string type = group[0].Type;
                if (string.Equals(type, "P", StringComparison.OrdinalIgnoreCase))
                {
                    primaryKey = constraintColumns;
                    for (int j = 0; j < constraintColumns.Count; j++)
                    {
                        primarySet.Add(constraintColumns[j]);
                    }
                }
                else if (string.Equals(type, "U", StringComparison.OrdinalIgnoreCase))
                {
                    if (constraintColumns.Count == 1)
                    {
                        singleUnique.Add(constraintColumns[0]);
                    }
                    else
                    {
                        uniqueConstraints.Add(new TableUniqueConstraint(nameOrder[i], constraintColumns));
                    }
                }
            }

            List<RawColumnRow> sorted = new List<RawColumnRow>(raw.Columns);
            sorted.Sort(CompareByOrdinal);
            List<TableColumnDefinition> columns = new List<TableColumnDefinition>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                RawColumnRow row = sorted[i];
                columns.Add(new TableColumnDefinition(
                    row.Column,
                    row.Ordinal,
                    row.DataType,
                    row.TypeName,
                    row.Length,
                    row.Precision,
                    row.Scale,
                    row.IsNullable,
                    primarySet.Contains(row.Column),
                    row.IsIdentity,
                    singleUnique.Contains(row.Column),
                    row.DefaultValue,
                    row.Comment));
            }

            return new TableDefinition(
                raw.Schema,
                raw.Name,
                raw.IsView,
                raw.Comment,
                columns,
                primaryKey,
                uniqueConstraints,
                BuildForeignKeys(foreignKeys),
                BuildCheckConstraints(checks));
        }

        /// <summary>
        /// 把外键行归成对象（D374）：同一外键的多列是一行一列，一个外键只出一个对象。
        /// <para>
        /// <b>具名约束</b>按名字聚（顺序 = 目录里名字首次出现的顺序）。
        /// </para>
        /// <para>
        /// <b>匿名约束</b>只有一份来源（SQLite 的 <c>PRAGMA foreign_key_list</c> 不给名字），
        /// 它没有名字可用，只能靠<b>目录顺序 + ordinal 回退</b>切分：SQL 按 <c>(id, seq)</c> 输出，
        /// 同一外键的行必相邻，而 <c>seq</c>（这里 +1 后从 1 开始）一回到更小的值就是下一个外键。
        /// <b>不能编一个假名</b>（如 <c>fk_1</c>）来代替：那名字在库里不存在，
        /// 调用方拿它去 <c>DROP FOREIGN KEY</c> 必然失败。
        /// </para>
        /// </summary>
        private static List<TableForeignKey> BuildForeignKeys(List<RawForeignKeyRow> rows)
        {
            Dictionary<string, List<RawForeignKeyRow>> named =
                new Dictionary<string, List<RawForeignKeyRow>>(StringComparer.OrdinalIgnoreCase);
            List<string> nameOrder = new List<string>();
            List<List<RawForeignKeyRow>> anonymous = new List<List<RawForeignKeyRow>>();
            List<RawForeignKeyRow> currentAnonymous = null;
            int lastAnonymousOrdinal = 0;

            for (int i = 0; i < rows.Count; i++)
            {
                RawForeignKeyRow row = rows[i];

                if (!string.IsNullOrEmpty(row.Name))
                {
                    List<RawForeignKeyRow> list;
                    if (!named.TryGetValue(row.Name, out list))
                    {
                        list = new List<RawForeignKeyRow>();
                        named.Add(row.Name, list);
                        nameOrder.Add(row.Name);
                    }

                    list.Add(row);
                    continue;
                }

                if (currentAnonymous == null || row.Ordinal <= lastAnonymousOrdinal)
                {
                    currentAnonymous = new List<RawForeignKeyRow>();
                    anonymous.Add(currentAnonymous);
                }

                currentAnonymous.Add(row);
                lastAnonymousOrdinal = row.Ordinal;
            }

            List<TableForeignKey> result =
                new List<TableForeignKey>(nameOrder.Count + anonymous.Count);
            for (int i = 0; i < nameOrder.Count; i++)
            {
                result.Add(BuildForeignKey(named[nameOrder[i]]));
            }

            for (int i = 0; i < anonymous.Count; i++)
            {
                result.Add(BuildForeignKey(anonymous[i]));
            }

            return result;
        }

        private static TableForeignKey BuildForeignKey(List<RawForeignKeyRow> group)
        {
            List<RawForeignKeyRow> sorted = new List<RawForeignKeyRow>(group);
            sorted.Sort(CompareForeignKeyColumns);

            List<string> columns = new List<string>(sorted.Count);
            List<string> referencedColumns = new List<string>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                columns.Add(sorted[i].Column);
                referencedColumns.Add(sorted[i].RefColumn);
            }

            // 名字 / 被引用表 / 两个引用动作取第一行：同一外键的每一行都是同一份事实。
            RawForeignKeyRow first = sorted[0];
            return new TableForeignKey(
                first.Name,
                columns,
                first.RefSchema,
                first.RefTable,
                referencedColumns,
                MapReferentialAction(first.OnDelete),
                MapReferentialAction(first.UpdateRule),
                MapDeferral(first.Deferral));
        }

        /// <summary>
        /// 目录里的延迟属性文本归成三种（D390）：<c>'DEFERRED'</c> / <c>'IMMEDIATE'</c>，
        /// 其余（NULL）一律 <see cref="DdlConstraintDeferral.Default"/>。
        /// </summary>
        private static DdlConstraintDeferral MapDeferral(string token)
        {
            if (string.Equals(token, "DEFERRED", StringComparison.OrdinalIgnoreCase))
            {
                return DdlConstraintDeferral.Deferred;
            }

            if (string.Equals(token, "IMMEDIATE", StringComparison.OrdinalIgnoreCase))
            {
                return DdlConstraintDeferral.Immediate;
            }

            return DdlConstraintDeferral.Default;
        }

        /// <summary>
        /// 目录里的引用动作文本归成三种（D364 / D377 各取一列，归法相同）。
        /// 其余取值（<c>NO ACTION</c> / <c>RESTRICT</c> / <c>SET DEFAULT</c>）一律 <c>None</c>。
        /// </summary>
        private static DdlReferentialAction MapReferentialAction(string token)
        {
            if (string.Equals(token, "CASCADE", StringComparison.OrdinalIgnoreCase))
            {
                return DdlReferentialAction.Cascade;
            }

            if (string.Equals(token, "SET NULL", StringComparison.OrdinalIgnoreCase))
            {
                return DdlReferentialAction.SetNull;
            }

            return DdlReferentialAction.None;
        }

        /// <summary>
        /// CHECK 行直接一行一对象（D374）：CHECK 不按列展开，所以<b>不走</b>按名字分组的路径。
        /// 三条能读到 CHECK 的方言各给一行；SQLite 根本不发这条查询（<c>ReadsCheckConstraints</c>）。
        /// </summary>
        private static List<TableCheckConstraint> BuildCheckConstraints(List<RawCheckRow> rows)
        {
            List<TableCheckConstraint> result = new List<TableCheckConstraint>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                result.Add(new TableCheckConstraint(rows[i].Name, rows[i].Expression));
            }

            return result;
        }

        private static int CompareByOrdinal(RawColumnRow left, RawColumnRow right)
        {
            return left.Ordinal.CompareTo(right.Ordinal);
        }

        private static int CompareByOrdinal(RawConstraintRow left, RawConstraintRow right)
        {
            return left.Ordinal.CompareTo(right.Ordinal);
        }

        private static int CompareForeignKeyColumns(RawForeignKeyRow left, RawForeignKeyRow right)
        {
            return left.Ordinal.CompareTo(right.Ordinal);
        }

        // ───────────────────────── 目标解析（折叠 / 实体） ─────────────────────────

        private IDdlIntrospectionDialect ResolveIntrospection()
        {
            _context.ThrowIfDisposed();
            return DdlCapabilityGuard.EnsureIntrospectionUsable(_context.Dialect);
        }

        /// <summary>供 <see cref="SchemaApi"/> 复用：解析表结构读取方言并检查释放状态。</summary>
        internal IDdlIntrospectionDialect ResolveIntrospectionDialect()
        {
            return ResolveIntrospection();
        }

        /// <summary>供 <see cref="SchemaApi"/> 复用：把「schema + 裸表名」折成物理目标。</summary>
        internal PhysicalTarget ResolvePhysicalTarget(string schema, string table)
        {
            _context.ThrowIfDisposed();
            LookupTarget target = FoldTarget(schema, table);
            return new PhysicalTarget(target.Schema, target.Name);
        }

        /// <summary>供 <see cref="SchemaApi"/> 复用：把实体折成物理目标。</summary>
        internal PhysicalTarget ResolvePhysicalEntityTarget(Type entityType)
        {
            _context.ThrowIfDisposed();
            LookupTarget target = ResolveEntityTarget(entityType);
            return new PhysicalTarget(target.Schema, target.Name);
        }

        private LookupTarget ResolveEntityTarget(Type entityType)
        {
            if (entityType == null)
            {
                throw new ArgumentException("实体类型不能为 null。", "entityTypes");
            }

            TableInfo info = MetadataCache.Get(entityType);
            return FoldTarget(info.Schema, info.TableName);
        }

        private LookupTarget FoldTarget(string schema, string table)
        {
            ISchemaCollapseDialect collapse = _context.Dialect as ISchemaCollapseDialect;
            if (collapse != null && collapse.CollapsesSchemaIntoTableName)
            {
                return new LookupTarget(
                    null, string.IsNullOrEmpty(schema) ? table : schema + "_" + table);
            }

            return new LookupTarget(schema, table);
        }

        private string FoldSchema(string schema)
        {
            ISchemaCollapseDialect collapse = _context.Dialect as ISchemaCollapseDialect;
            if (collapse != null && collapse.CollapsesSchemaIntoTableName)
            {
                return null;
            }

            return schema;
        }

        private List<string> FoldNames(string schema, string[] names)
        {
            List<string> physical = new List<string>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                if (string.IsNullOrEmpty(names[i]))
                {
                    throw new ArgumentException("表名不能为空。", "names");
                }

                physical.Add(FoldTarget(schema, names[i]).Name);
            }

            return physical;
        }

        private List<SchemaGroup> GroupTargets(List<LookupTarget> targets)
        {
            List<SchemaGroup> groups = new List<SchemaGroup>();
            Dictionary<string, SchemaGroup> bySchema =
                new Dictionary<string, SchemaGroup>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < targets.Count; i++)
            {
                LookupTarget target = targets[i];
                string schemaKey = target.Schema ?? string.Empty;
                SchemaGroup group;
                if (!bySchema.TryGetValue(schemaKey, out group))
                {
                    group = new SchemaGroup();
                    group.Schema = target.Schema;
                    group.Names = new List<string>();
                    bySchema.Add(schemaKey, group);
                    groups.Add(group);
                }

                if (!ContainsIgnoreCase(group.Names, target.Name))
                {
                    group.Names.Add(target.Name);
                }
            }

            return groups;
        }

        // ───────────────────────── 结果校验 / 排序 ─────────────────────────

        private static List<TableDefinition> VerifyAndOrder(
            List<TableDefinition> definitions, List<string> requestedNames)
        {
            List<string> missing = new List<string>();
            List<TableDefinition> ordered = new List<TableDefinition>(definitions.Count);
            for (int i = 0; i < requestedNames.Count; i++)
            {
                TableDefinition found = FindByName(definitions, requestedNames[i]);
                if (found == null)
                {
                    missing.Add(requestedNames[i]);
                }
                else if (!ContainsReference(ordered, found))
                {
                    ordered.Add(found);
                }
            }

            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    "以下表 / 视图在库中不存在：" + string.Join(", ", missing.ToArray()) + "。"
                    + "名字按数据字典的物理名匹配；折叠方言（Oracle / SQLite）下 "
                    + "schema 会并进表名（schema_table）。");
            }

            return ordered;
        }

        private static List<TableDefinition> VerifyAndOrderTargets(
            List<TableDefinition> definitions, List<LookupTarget> targets, bool verifyAll)
        {
            List<TableDefinition> ordered = new List<TableDefinition>(targets.Count);
            List<string> missing = new List<string>();
            for (int i = 0; i < targets.Count; i++)
            {
                LookupTarget target = targets[i];
                TableDefinition found = FindByName(definitions, target.Name);
                if (found == null)
                {
                    if (verifyAll)
                    {
                        missing.Add(target.Name);
                    }

                    continue;
                }

                if (!ContainsReference(ordered, found))
                {
                    ordered.Add(found);
                }
            }

            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    "以下实体映射的表 / 视图在库中不存在：" + string.Join(", ", missing.ToArray()) + "。"
                    + "请先建表，或检查 [Table] 上的 schema / 表名。");
            }

            return ordered;
        }

        private static List<TableDefinition> SortDefinitions(List<TableDefinition> definitions)
        {
            List<TableDefinition> sorted = new List<TableDefinition>(definitions);
            sorted.Sort(delegate(TableDefinition left, TableDefinition right)
            {
                int bySchema = string.Compare(
                    left.Schema ?? string.Empty, right.Schema ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase);
                if (bySchema != 0)
                {
                    return bySchema;
                }

                return string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            });
            return sorted;
        }

        private static TableDefinition FindByName(List<TableDefinition> definitions, string name)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                if (string.Equals(definitions[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return definitions[i];
                }
            }

            return null;
        }

        private static bool ContainsReference(List<TableDefinition> definitions, TableDefinition target)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                if (object.ReferenceEquals(definitions[i], target))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsIgnoreCase(List<string> names, string name)
        {
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void EnsureAllBySchemaSupported(string schema, string method)
        {
            if (string.IsNullOrEmpty(schema))
            {
                return;
            }

            ISchemaCollapseDialect collapse = _context.Dialect as ISchemaCollapseDialect;
            if (collapse != null && collapse.CollapsesSchemaIntoTableName)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 “" + _context.Dialect.Name + "” 把 schema 折叠进表名，"
                    + method + "(schema) 无法按 schema 过滤（schema 不是独立的一层）。"
                    + "请改用 " + method + "() 取当前 schema 的全部对象，或按表名用 GetTablesIn(schema, …)。",
                    "DDL.INTROSPECT",
                    _context.Dialect.Name,
                    null);
            }
        }

        private InvalidOperationException TableMissing(LookupTarget target)
        {
            string fullName = string.IsNullOrEmpty(target.Schema)
                ? target.Name
                : target.Schema + "." + target.Name;
            return new InvalidOperationException(
                "表 / 视图 \"" + fullName + "\" 在库中不存在。名字按数据字典的物理名匹配；"
                + "折叠方言（Oracle / SQLite）下 schema 会并进表名（schema_table）。");
        }

        // ───────────────────────── 读器取值 ─────────────────────────

        internal static int RequireOrdinal(DbDataReader reader, string alias)
        {
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (string.Equals(reader.GetName(i), alias, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            throw new InvalidOperationException(
                "表结构读取的结果列缺少 \"" + alias + "\"。这是 provider 的目录查询没有按契约给别名，"
                + "不是调用方能修的。");
        }

        internal static string GetString(DbDataReader reader, int ordinal)
        {
            object value = reader.GetValue(ordinal);
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            return Convert.ToString(value);
        }

        /// <summary>
        /// 注释列的空串归一成 null（MySQL 对「没有注释」返回空串，其余方言返回 NULL）。
        /// </summary>
        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        internal static int GetInt32(DbDataReader reader, int ordinal)
        {
            object value = reader.GetValue(ordinal);
            if (value == null || value == DBNull.Value)
            {
                return 0;
            }

            return Convert.ToInt32(value);
        }

        internal static int? GetNullableInt32(DbDataReader reader, int ordinal)
        {
            object value = reader.GetValue(ordinal);
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            return Convert.ToInt32(value);
        }

        internal static bool GetBoolean(DbDataReader reader, int ordinal)
        {
            object value = reader.GetValue(ordinal);
            if (value == null || value == DBNull.Value)
            {
                return false;
            }

            if (value is bool)
            {
                return (bool)value;
            }

            return Convert.ToInt32(value) != 0;
        }

        internal static ParameterSpec[] ToArray(IList<ParameterSpec> parameters)
        {
            if (parameters == null || parameters.Count == 0)
            {
                return new ParameterSpec[0];
            }

            ParameterSpec[] array = new ParameterSpec[parameters.Count];
            parameters.CopyTo(array, 0);
            return array;
        }

        private static List<string> Slice(List<string> source, int offset, int count)
        {
            int take = Math.Min(count, source.Count - offset);
            List<string> chunk = new List<string>(take);
            for (int i = 0; i < take; i++)
            {
                chunk.Add(source[offset + i]);
            }

            return chunk;
        }

        private static string TableKey(string schema, string table)
        {
            return (schema ?? string.Empty) + "\u0001" + (table ?? string.Empty);
        }

        // ───────────────────────── 中间模型 ─────────────────────────

        private sealed class LookupTarget
        {
            public string Schema;
            public string Name;

            public LookupTarget(string schema, string name)
            {
                Schema = schema;
                Name = name;
            }
        }

        /// <summary>物理目标（schema 已按折叠规则处理），供 <see cref="SchemaApi"/> 使用。</summary>
        internal sealed class PhysicalTarget
        {
            public string Schema;
            public string Name;

            public PhysicalTarget(string schema, string name)
            {
                Schema = schema;
                Name = name;
            }
        }

        private sealed class SchemaGroup
        {
            public string Schema;
            public List<string> Names;
        }

        private sealed class RawTable
        {
            public string Schema;
            public string Name;
            public bool IsView;
            public string Comment;
            public List<RawColumnRow> Columns;
        }

        private sealed class RawColumnRow
        {
            public string Schema;
            public string Table;
            public bool IsView;
            public string TableComment;
            public string Column;
            public int Ordinal;
            public string TypeName;
            public string DataType;
            public int? Length;
            public int? Precision;
            public int? Scale;
            public bool IsNullable;
            public bool IsIdentity;
            public string DefaultValue;
            public string Comment;
        }

        private sealed class RawConstraintRow : RawTableScopedRow
        {
            public string Name;
            public string Type;
            public string Column;
            public int Ordinal;
        }

        /// <summary>外键目录行（D374）：一列一行。</summary>
        private sealed class RawForeignKeyRow : RawTableScopedRow
        {
            public string Name;
            public string Column;
            public int Ordinal;
            public string RefSchema;
            public string RefTable;
            public string RefColumn;
            public string OnDelete;

            /// <summary><c>ON UPDATE</c> 侧的取值文本（D377）；Oracle 恒 null。</summary>
            public string UpdateRule;

            /// <summary>延迟属性文本（D390）：<c>DEFERRED</c> / <c>IMMEDIATE</c> / null；读不到与不可延迟同为 null。</summary>
            public string Deferral;
        }

        /// <summary>CHECK 目录行（D374）：一行就是一条约束。</summary>
        private sealed class RawCheckRow : RawTableScopedRow
        {
            public string Name;
            public string Expression;
        }

        /// <summary>带「属于哪张表」的目录行基类（只在归并阶段用）。</summary>
        private abstract class RawTableScopedRow
        {
            public string Schema;
            public string Table;
        }
    }
}

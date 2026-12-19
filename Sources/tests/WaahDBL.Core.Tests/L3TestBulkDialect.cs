using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>Oracle 形态的 L3 方言替身</b>：staging 建表<b>隐式提交</b>（⇒ 核心层不自开事务），
    /// 且落目标 SQL 是 <c>MERGE</c> 风格（引用目标表名 + staging 名）。
    /// <para>
    /// <b>为什么单独成一个文件</b>：它同时被两组用例需要 ——
    /// <c>DmlBulkStagingConnectionTests</c>（四步是否同连接）与
    /// <c>BulkColumnLengthGuardTests</c>（staging 灌数是否也走 Length 守卫）。
    /// 嵌在某一组里就只能被那一组用，另一组只能复制一份 —— 而复制出来的替身一旦漂移，
    /// 「两组用例其实测的是两个不同的方言」这种漏洞不会有任何提示。
    /// </para>
    /// </summary>
    internal sealed class L3TestBulkDialect : TempTableTestDialect, IUpdateDeleteBulkDialect
    {
        bool IUpdateDeleteBulkDialect.StagingDdlImplicitCommit
        {
            get { return true; }
        }

        string IUpdateDeleteBulkDialect.NewStagingTableName(string targetSchema)
        {
            return "#stg";
        }

        string IUpdateDeleteBulkDialect.RenderCreateStagingTable(
            string tempTableName, IList<ColumnInfo> columns)
        {
            return "CREATE GLOBAL TEMPORARY TABLE " + tempTableName;
        }

        string IUpdateDeleteBulkDialect.RenderDropStagingTable(string tempTableName)
        {
            return "DROP TABLE " + tempTableName;
        }

        void IUpdateDeleteBulkDialect.BulkLoad(
            DbConnection connection, DbTransaction transaction,
            string tempTableName, IList<ColumnInfo> columns, IList<object> entities)
        {
            // 灌数走驱动专有通道；本替身只关心「用的是哪条连接」「灌数前有没有过守卫」，不真的写。
        }

        RenderedSql IUpdateDeleteBulkDialect.RenderUpdateFromStaging(
            string targetSchema, string targetTable, string tempTableName,
            IList<ColumnInfo> keys, IList<ColumnInfo> setColumns)
        {
            return new RenderedSql(
                "UPDATE \"" + targetTable + "\" SET x = s.x FROM \"" + tempTableName + "\" s",
                new List<ParameterSpec>());
        }

        RenderedSql IUpdateDeleteBulkDialect.RenderSelectFromStaging(
            string targetSchema, string targetTable, string tempTableName,
            IList<ColumnInfo> keys, IList<ColumnInfo> columns)
        {
            return new RenderedSql(
                "SELECT * FROM \"" + targetTable + "\" JOIN \"" + tempTableName + "\"",
                new List<ParameterSpec>());
        }

        RenderedSql IUpdateDeleteBulkDialect.RenderDeleteFromStaging(
            string targetSchema, string targetTable, string tempTableName, IList<ColumnInfo> keys)
        {
            return new RenderedSql(
                "DELETE \"" + targetTable + "\" FROM \"" + tempTableName + "\"",
                new List<ParameterSpec>());
        }
    }
}

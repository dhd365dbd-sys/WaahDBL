using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsert
{
    /// <summary>
    /// <b>MySQL 批量灌数的目标表名必须自己加引用符</b>（P47）。
    /// <para>
    /// <b>背景</b>：<c>MySqlBulkCopy.DestinationTableName</c> 被驱动<b>原样</b>拼进
    /// <c>LOAD DATA … INTO TABLE &lt;名字&gt;</c>，官方文档原话是
    /// 「This name needs to be quoted if it contains special characters」——
    /// 也就是说驱动<b>不做转义</b>。
    /// </para>
    /// <para>
    /// <b>所以「schema.table」不是错，但只对普通名字成立</b>：MySQL 会把裸的点解析成「库分隔符」，
    /// 于是 <c>waahdbltest.smoke_bulk</c> 一直能跑（既有 118 条批量真库用例就是证据）。
    /// 可一旦库名或表名里有特殊字符（空格、连字符、反引号），裸拼就<b>语法错</b>；
    /// 带反引号时更是<b>拼接注入</b>。
    /// </para>
    /// <para>
    /// <b>本用例用「表名带空格」把这条差异变成可执行的判据</b>：修前
    /// <c>LOAD DATA … INTO TABLE waahdbltest.bulk weird</c> 直接语法错；
    /// 修后渲染成 <c>`waahdbltest`.`bulk weird`</c> 正常灌入。
    /// 这也是 MySQL 唯一能离线造出「必须加引用符」的场景 —— 普通名字两边都能跑，测不出区别。
    /// </para>
    /// </summary>
    public class MySqlQuotedBulkTargetTests
    {
        private const string Schema = "waahdbltest";
        private const string Table = "bulk weird";

        [Table(Table, Schema = Schema)]
        public class WeirdNameRow
        {
            [Column(Name = "id")]
            public long Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }
        }

        private static void DropQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS `" + Schema + "`.`" + Table + "`");
            }
            catch
            {
                // 清理失败不掩盖原始异常。
            }
        }

        [RealDbFact(DbEngine.MySql)]
        public void 表名含空格时_批量灌数仍然可用()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                DropQuietly(db);
                db.Ado.ExecuteSql(
                    "CREATE TABLE `" + Schema + "`.`" + Table + "` ("
                    + "`id` bigint NOT NULL, `name` varchar(50) NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");

                try
                {
                    db.InsertInto<WeirdNameRow>()
                        .Values(new List<WeirdNameRow>
                        {
                            new WeirdNameRow { Id = 1, Name = "a" },
                            new WeirdNameRow { Id = 2, Name = "b" }
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                    Assert.Equal(2, db.From<WeirdNameRow>().Count());
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }
    }
}

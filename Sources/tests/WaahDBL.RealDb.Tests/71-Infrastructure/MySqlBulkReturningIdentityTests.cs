using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>MySQL 的 <c>ReturnIdentity</c> 端到端验证</b>。
    /// <para>
    /// ★ <b>这是唯一 <see cref="IdentitySource.AfterQuery"/> 的实现</b>：
    /// 单条多行 <c>VALUES</c> 插入 → 同会话读 <c>LAST_INSERT_ID()</c> → 逐个 <c>+1</c> 推算。
    /// 用例必须钉住两件事：
    /// </para>
    /// <list type="number">
    /// <item><b><c>IdentitySource == AfterQuery</c></b> —— 让调用方知道这不是原子返回；</item>
    /// <item><b>推算出的 Id 真能对应上</b> —— 逐行核对（否则「连续」这个前提就只是臆想）。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class MySqlBulkReturningIdentityTests
    {
        private const string DdlDrop = "DROP TABLE IF EXISTS `waahdbltest`.`ret_bulk`";

        private const string DdlCreate =
            "CREATE TABLE `waahdbltest`.`ret_bulk` ("
            + "`id` int NOT NULL AUTO_INCREMENT, "
            + "`name` varchar(50) NULL, "
            + "`amount` decimal(18,2) NULL, "
            + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

        [Table("ret_bulk", Schema = "waahdbltest")]
        public class MySqlBulkProbe
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            public string Name { get; set; }

            [Column(Name = "amount")]
            public decimal Amount { get; set; }
        }

        /// <summary>
        /// <b>公共 API 全链路</b>：300 行 → <c>AfterQuery</c> 推算的 Id 全部回填并逐行核对。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void 公共API_ReturnIdentity_回填实体Id()
        {
            const int rowCount = 300;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<MySqlBulkProbe> rows = new List<MySqlBulkProbe>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new MySqlBulkProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Amount = 1.23456m + i
                        });
                    }

                    BulkResult result = db.InsertInto<MySqlBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    // ★ 核心断言：来源必须是 AfterQuery（不是 Native）。
                    Assert.Equal(IdentitySource.AfterQuery, result.IdentitySource);

                    Assert.NotNull(result.Identities);
                    Assert.Equal(rowCount, result.Identities.Count);
                    Assert.Equal(rowCount, result.AffectedRows);

                    // ★ D356：MySQL 为回写 Id 放弃了 LOAD DATA，改走多行 VALUES（通道必须可观测）。
                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);

                    // 推算的 Id 必须「按会话步长递增」（simple insert 单语句内无间隙）。
                    // ★ 不写死 +1：服务器的 auto_increment_increment 可能就是 2/3（多主复制），
                    //   写死会让本用例在那种环境里<b>误红</b>。步长是环境事实，不是实现细节。
                    long step = Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT @@auto_increment_increment"),
                        CultureInfo.InvariantCulture);
                    for (int i = 1; i < result.Identities.Count; i++)
                    {
                        Assert.Equal(result.Identities[i - 1] + step, result.Identities[i]);
                    }

                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.True(rows[i].Id > 0, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 行 Id 未回填。");
                        Assert.Equal(result.Identities[i], (long)rows[i].Id);
                    }

                    // 逐行核对：该 Id 对应的行就是那一行（证明推算没有偏移）。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object storedName = db.Ado.ExecuteScalar(
                            "SELECT `name` FROM `waahdbltest`.`ret_bulk` WHERE `id` = "
                            + rows[i].Id.ToString(CultureInfo.InvariantCulture));

                        Assert.Equal(
                            "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Convert.ToString(storedName, CultureInfo.InvariantCulture));
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        /// <summary>
        /// <b>会话步长 ≠ 1 时，推算的 Id 仍必须对应正确</b>（D357）。
        /// <para>
        /// <c>auto_increment_increment</c> 默认 1，但<b>多主复制 / Galera 集群常设成 2、3</b>。
        /// 那时库分配的是 <c>101, 103, 105…</c>，而「<c>first + i</c>」会给出 <c>101, 102, 103…</c> ——
        /// <b>除第一行外全部错位，且不抛任何异常</b>（<c>affected == Count</c> 也拦不住）。
        /// </para>
        /// <para>
        /// ★ <b>断言方式刻意不假定步长</b>：不写「相邻 +1」也不写「+2」，而是
        /// 从库里按 <c>name</c> 查出该行<b>真实分配的 id</b>，再与回填值逐行比。
        /// 这样用例不会把「步长恰好是 2」这个实现细节写死 —— 换任何步长都成立。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void 会话步长为2_推算的Id仍对应正确()
        {
            const int rowCount = 5;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                try
                {
                    // ★ 会话变量是连接级的，必须与 bulk 用同一条连接（同一个 context 即满足）。
                    db.Ado.ExecuteSql("SET SESSION auto_increment_increment = 2");

                    // 先证明「设置真的生效了」——否则本用例会变成空跑（默认 1 也能过）。
                    long step = Convert.ToInt64(
                        db.Ado.ExecuteScalar("SELECT @@auto_increment_increment"),
                        CultureInfo.InvariantCulture);
                    Assert.Equal(2L, step);

                    db.Ado.ExecuteSql(DdlDrop);
                    db.Ado.ExecuteSql(DdlCreate);

                    List<MySqlBulkProbe> rows = new List<MySqlBulkProbe>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new MySqlBulkProbe
                        {
                            Name = "row-" + i.ToString(CultureInfo.InvariantCulture),
                            Amount = i
                        });
                    }

                    BulkResult result = db.InsertInto<MySqlBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    Assert.Equal(IdentitySource.AfterQuery, result.IdentitySource);
                    Assert.Equal(rowCount, result.Identities.Count);

                    // ★ 核心：回填的 Id 必须等于库给该行真实分配的 Id（按 name 反查）。
                    for (int i = 0; i < rows.Count; i++)
                    {
                        object actualRaw = db.Ado.ExecuteScalar(
                            "SELECT `id` FROM `waahdbltest`.`ret_bulk` WHERE `name` = 'row-"
                            + i.ToString(CultureInfo.InvariantCulture) + "'");

                        Assert.NotNull(actualRaw);
                        long actual = Convert.ToInt64(actualRaw, CultureInfo.InvariantCulture);

                        Assert.Equal(actual, (long)rows[i].Id);
                        Assert.Equal(actual, result.Identities[i]);
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);

                    // ★ 必须复位：连接回池后会话变量会跟着走，否则污染后续用例。
                    db.Ado.ExecuteSql("SET SESSION auto_increment_increment = 1");
                }
            }
        }

        /// <summary>
        /// <b>对照：<c>ReturnIdentity = false</c> 时不回填</b>。
        /// <para>
        /// MySQL 有原生通道（<c>LOAD DATA</c>），所以默认策略能跑 ——
        /// 这条同时证明「新选项默认关闭时仍走原生通道」。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void 对照_默认不回填Id()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    List<MySqlBulkProbe> rows = new List<MySqlBulkProbe>();
                    rows.Add(new MySqlBulkProbe { Name = "x", Amount = 1m });

                    BulkResult result = db.InsertInto<MySqlBulkProbe>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                    Assert.Equal(IdentitySource.None, result.IdentitySource);
                    Assert.Null(result.Identities);
                    Assert.Equal(0, rows[0].Id);
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }
    }
}

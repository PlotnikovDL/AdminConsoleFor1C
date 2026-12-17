using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Tests.Services;

public sealed class OneCRacOutputParserTests
{
    [Fact]
    public void ParseObjects_ReturnsKeyValueBlocks()
    {
        const string output = """
            cluster                       : 11111111-1111-1111-1111-111111111111
            name                          : "Основной кластер"
            host                          : "server01"
            port                          : 1541

            cluster                       : 22222222-2222-2222-2222-222222222222
            name                          : "Резервный кластер"
            host                          : "server02"
            port                          : 2541
            """;

        var objects = OneCRacOutputParser.ParseObjects(output);

        Assert.Equal(2, objects.Count);
        Assert.Equal("11111111-1111-1111-1111-111111111111", objects[0]["cluster"]);
        Assert.Equal("\"Резервный кластер\"", objects[1]["name"]);
    }

    [Fact]
    public void FromProperties_ReturnsClusterInfo()
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["cluster"] = "11111111-1111-1111-1111-111111111111",
            ["name"] = "\"Основной кластер\"",
            ["host"] = "\"localhost\"",
            ["port"] = "1541",
            ["security-level"] = "0",
            ["load-balancing-mode"] = "performance"
        };

        var cluster = OneCClusterInfo.FromProperties(properties);

        Assert.Equal("Основной кластер", cluster.NameText);
        Assert.Equal("localhost:1541", cluster.AddressText);
        Assert.Equal("0", cluster.SecurityLevelText);
        Assert.Equal("performance", cluster.LoadBalancingModeText);
    }

    [Fact]
    public void ParseObjects_PreservesMultilineQuotedValuesWithColonsAndBlankLines()
    {
        const string output = "infobase : 44444444-4444-4444-4444-444444444444\r\n"
            + "name     : \"Trade\"\r\n"
            + "descr    : \"Первая строка   \r\n"
            + "Вторая строка: с двоеточием\r\n"
            + "\r\n"
            + "  Третья строка с отступом\"   \r\n"
            + "dbms     : MSSQLServer\r\n"
            + "\r\n"
            + "infobase : 55555555-5555-5555-5555-555555555555\r\n"
            + "descr    : \"\"\r\n";

        var objects = OneCRacOutputParser.ParseObjects(output);

        Assert.Equal(2, objects.Count);
        Assert.Equal("\"Первая строка   \nВторая строка: с двоеточием\n\n  Третья строка с отступом\"", objects[0]["descr"]);
        Assert.Equal("MSSQLServer", objects[0]["dbms"]);
        Assert.Equal("\"\"", objects[1]["descr"]);
    }

    [Fact]
    public void ParseObjects_HandlesEscapedQuotesAndWindowsPathsAndUnclosedQuote()
    {
        const string output = "a : \"Текст с \"\"кавычками\"\"\"\n"
            + "b : \"Текст с \\\"экранированием\\\"\"\n"
            + "c : \"C:\\ProgramData\\1C\\licenses\\file.lic\"\n"
            + "d : unquoted\"mid\n"
            + "e : \"незакрытая\nстрока";

        var objects = OneCRacOutputParser.ParseObjects(output);
        var item = Assert.Single(objects);

        Assert.Equal("\"Текст с \"\"кавычками\"\"\"", item["a"]);
        Assert.Equal("\"Текст с \\\"экранированием\\\"\"", item["b"]);
        Assert.Equal("\"C:\\ProgramData\\1C\\licenses\\file.lic\"", item["c"]);
        Assert.Equal("unquoted\"mid", item["d"]);
        Assert.Equal("\"незакрытая\nстрока", item["e"]);
    }

    [Fact]
    public void FromProperties_ReturnsInfobaseSummaryInfo()
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["infobase"] = "44444444-4444-4444-4444-444444444444",
            ["cluster"] = "55555555-5555-5555-5555-555555555555",
            ["name"] = "\"Управление торговлей\"",
            ["descr"] = "\"Рабочая база\"",
            ["dbms"] = "MSSQLServer",
            ["db-server"] = "sql01",
            ["db-name"] = "ut",
            ["db-user"] = "sa",
            ["security-level"] = "1",
            ["license-distribution"] = "allow",
            ["sessions-deny"] = "off",
            ["scheduled-jobs-deny"] = "on"
        };

        var infobase = OneCInfobaseSummaryInfo.FromProperties(properties);

        Assert.Equal("Управление торговлей", infobase.NameText);
        Assert.Equal("55555555-5555-5555-5555-555555555555", infobase.ClusterUuidText);
        Assert.Equal("Рабочая база", infobase.DescriptionText);
        Assert.Contains("СУБД: MS SQL Server", infobase.DatabaseText);
        Assert.Contains("Сервер: sql01", infobase.DatabaseText);
        Assert.Contains("База: ut", infobase.DatabaseText);
        Assert.Contains("Пользователь: sa", infobase.DatabaseText);
        Assert.Equal("Защищенное соединение: только соединение", infobase.SecurityText);
        Assert.Contains("Защищенное соединение: только соединение", infobase.SecurityAndLicensingText);
        Assert.Contains("Лицензии: выдаются", infobase.SecurityAndLicensingText);
        Assert.Contains("Лицензии: выдаются", infobase.RestrictionsText);
        Assert.Contains("Вход пользователей: разрешен", infobase.RestrictionsText);
        Assert.Contains("Регламентные задания: заблокированы", infobase.RestrictionsText);
        Assert.True(infobase.AreSessionsAllowed);
        Assert.False(infobase.AreScheduledJobsAllowed);
    }
}

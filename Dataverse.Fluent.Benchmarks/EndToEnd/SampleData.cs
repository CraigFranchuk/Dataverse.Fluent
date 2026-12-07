using System.Globalization;
using System.Text;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>Records to send, and response bodies in the shapes Dataverse returns.</summary>
internal static class SampleData
{
    private const string Base = FakeHandler.BaseUrl;

    private const string Description =
        "Contoso is a fictional company used in documentation and samples; this text stands in for a typical description " +
        "column of a couple of hundred characters in an account record.";

    public static Guid Id(int i) => new(i + 1, 0x1234, 0x5678, 1, 2, 3, 4, 5, 6, 7, 8);

    public static Account NewAccount(int i) => new()
    {
        Name = $"Contoso {i}",
        AccountNumber = $"ACC-{i:D6}",
        Revenue = 123456.78m + i,
        NumberOfEmployees = 250 + i,
        StateCode = 0,
        Telephone1 = "555-0100",
        EmailAddress1 = $"info{i}@contoso.example.com",
        WebsiteUrl = $"https://contoso{i}.example.com",
        Address1Line1 = $"{i} Main Street",
        Address1City = "Seattle",
        Address1State = "WA",
        Address1PostalCode = "98101",
        Address1Country = "United States",
        Description = Description,
        CreditLimit = 50000m,
        IndustryCode = 7,
        PrimaryContactId = Id(i + 500_000),
    };

    public static List<Account> NewAccounts(int count) => [.. Enumerable.Range(0, count).Select(NewAccount)];

    /// <summary>One account, with two expanded contacts and the link to the rest when <paramref name="expand"/>.</summary>
    public static byte[] Record(bool expand)
    {
        var json = new StringBuilder(1600);
        AppendAccount(json, 7, expand);
        return Encoding.UTF8.GetBytes(json.ToString());
    }

    /// <summary>A page of a query.</summary>
    public static byte[] Page(int rows, bool expand)
    {
        var json = new StringBuilder(rows * (expand ? 1700 : 900));
        json.Append("{\"@odata.context\":\"").Append(Base).Append("/$metadata#accounts(name,revenue)\",\"value\":[");
        for (var i = 0; i < rows; i++)
        {
            if (i > 0)
                json.Append(',');
            AppendAccount(json, i, expand);
        }

        json.Append("]}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }

    /// <summary>A page of changes: one record in twenty is a deletion.</summary>
    public static byte[] Delta(int rows)
    {
        var json = new StringBuilder(rows * 900);
        json.Append("{\"@odata.context\":\"").Append(Base).Append("/$metadata#accounts(name,revenue)/$delta\",\"@odata.deltaLink\":\"")
            .Append(Base).Append("/accounts?$select=name,revenue&$deltatoken=919042%2108%2f22%2f2026%2008%3a10%3a44\",\"value\":[");
        for (var i = 0; i < rows; i++)
        {
            if (i > 0)
                json.Append(',');

            if (i % 20 == 19)
            {
                json.Append("{\"@odata.context\":\"").Append(Base).Append("/$metadata#accounts/$deletedEntity\",\"id\":\"")
                    .Append(Id(i)).Append("\",\"reason\":\"deleted\"}");
            }
            else
            {
                AppendAccount(json, i, expand: false);
            }
        }

        json.Append("]}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }

    /// <summary>The response to a bulk create of <paramref name="count"/> records.</summary>
    public static byte[] BulkIds(int count)
        => Encoding.UTF8.GetBytes("{\"Ids\":[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"\"{Id(i)}\"")) + "]}");

    /// <summary>The response to one changeset of <paramref name="count"/> creates: each a 204 with the record's URL.</summary>
    public static (byte[] Body, string Boundary) BatchCreateResponse(int count)
    {
        const string Batch = "batchresponse_5e3a1c0e-7d6f-4c2b-9a11-0f1e2d3c4b5a";
        const string Changeset = "changesetresponse_1f2c3d4e-5a6b-4c7d-8e9f-0a1b2c3d4e5f";
        var body = new StringBuilder(count * 420);
        body.Append("--").Append(Batch).Append("\r\n")
            .Append("Content-Type: multipart/mixed; boundary=").Append(Changeset).Append("\r\n\r\n");
        for (var i = 0; i < count; i++)
        {
            var url = $"{Base}/accounts({Id(i)})";
            body.Append("--").Append(Changeset).Append("\r\n")
                .Append("Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\nContent-ID: ").Append(i + 1).Append("\r\n\r\n")
                .Append("HTTP/1.1 204 No Content\r\nOData-Version: 4.0\r\nLocation: ").Append(url)
                .Append("\r\nOData-EntityId: ").Append(url).Append("\r\n\r\n\r\n");
        }

        body.Append("--").Append(Changeset).Append("--\r\n--").Append(Batch).Append("--\r\n");
        return (Encoding.UTF8.GetBytes(body.ToString()), Batch);
    }

    /// <summary>The response to <paramref name="count"/> retrieves in a batch: each a 200 with one record.</summary>
    public static (byte[] Body, string Boundary) BatchRetrieveResponse(int count)
    {
        const string Batch = "batchresponse_7a9b1c2d-3e4f-4a5b-8c6d-7e8f9a0b1c2d";
        var body = new StringBuilder(count * 1100);
        for (var i = 0; i < count; i++)
        {
            body.Append("--").Append(Batch).Append("\r\n")
                .Append("Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n")
                .Append("HTTP/1.1 200 OK\r\nContent-Type: application/json; odata.metadata=minimal\r\nOData-Version: 4.0\r\n\r\n");
            AppendAccount(body, i, expand: false);
            body.Append("\r\n");
        }

        body.Append("--").Append(Batch).Append("--\r\n");
        return (Encoding.UTF8.GetBytes(body.ToString()), Batch);
    }

    private static void AppendAccount(StringBuilder json, int i, bool expand)
    {
        var id = Id(i);
        json.Append("{\"@odata.etag\":\"W/\\\"").Append(4_000_000 + i).Append("\\\"\"")
            .Append(",\"accountid\":\"").Append(id).Append('"')
            .Append(",\"name\":\"Contoso ").Append(i).Append('"')
            .Append(",\"accountnumber\":\"ACC-").Append(i.ToString("D6", CultureInfo.InvariantCulture)).Append('"')
            .Append(",\"revenue\":").Append((123456.78m + i).ToString(CultureInfo.InvariantCulture))
            .Append(",\"numberofemployees\":").Append(250 + i)
            .Append(",\"createdon\":\"2026-11-01T12:34:56Z\"")
            .Append(",\"modifiedon\":\"2026-11-20T08:15:00Z\"")
            .Append(",\"statecode\":0,\"statuscode\":1")
            .Append(",\"telephone1\":\"555-0100\"")
            .Append(",\"emailaddress1\":\"info").Append(i).Append("@contoso.example.com\"")
            .Append(",\"websiteurl\":\"https://contoso").Append(i).Append(".example.com\"")
            .Append(",\"address1_line1\":\"").Append(i).Append(" Main Street\"")
            .Append(",\"address1_city\":\"Seattle\",\"address1_stateorprovince\":\"WA\",\"address1_postalcode\":\"98101\"")
            .Append(",\"address1_country\":\"United States\"")
            .Append(",\"description\":\"").Append(Description).Append('"')
            .Append(",\"creditlimit\":50000.00,\"industrycode\":7")
            .Append(",\"_primarycontactid_value\":\"").Append(Id(i + 500_000)).Append('"');

        if (expand)
        {
            json.Append(",\"contact_customer_accounts\":[");
            for (var c = 0; c < 2; c++)
            {
                if (c > 0)
                    json.Append(',');

                json.Append("{\"@odata.etag\":\"W/\\\"").Append(9_000_000 + i * 2 + c).Append("\\\"\"")
                    .Append(",\"contactid\":\"").Append(Id(1_000_000 + i * 2 + c)).Append('"')
                    .Append(",\"fullname\":\"Alex Example ").Append(c).Append('"')
                    .Append(",\"firstname\":\"Alex\",\"lastname\":\"Example ").Append(c).Append('"')
                    .Append(",\"emailaddress1\":\"alex").Append(c).Append("@contoso.example.com\"")
                    .Append(",\"telephone1\":\"555-0101\",\"jobtitle\":\"Purchasing Manager\"")
                    .Append(",\"createdon\":\"2026-11-02T09:00:00Z\"}");
            }

            // Dataverse puts the link on every record of a query, whether or not rows were left out.
            json.Append("],\"contact_customer_accounts@odata.nextLink\":\"").Append(Base).Append("/accounts(").Append(id)
                .Append(")/contact_customer_accounts?$select=fullname\"");
        }

        json.Append('}');
    }
}

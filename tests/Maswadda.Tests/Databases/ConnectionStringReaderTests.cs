using Maswadda.Application.Databases;
using Xunit;

namespace Maswadda.Tests.Databases;

public sealed class ConnectionStringReaderTests
{
    [Fact]
    public void SqlServer_WithAPassword_IsSplit()
    {
        ConnectionStringResult read = ConnectionStringReader.Read("Server=tcp:db.example.com,1433;Initial Catalog=Shop;User ID=reader;Password=\"p;w=1\";TrustServerCertificate=yes;MultipleActiveResultSets=True");
        Assert.Equal(new DatabaseConnection { Server = "tcp:db.example.com,1433", Database = "Shop", UseWindowsSignIn = false, User = "reader", TrustServerCertificate = true }, read.Connection);
        Assert.Equal("p;w=1", read.Password);
        Assert.Equal("Not used: multipleactiveresultsets.", read.Notice);
    }

    [Theory]
    [InlineData(@"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=SSPI", true, true)]
    [InlineData("Server=.;Trusted_Connection=True;Encrypt=False", true, false)]
    [InlineData("Server=.;Uid=a;Pwd=b;Encrypt=Strict", false, true)]
    public void SignIn_AndEncryption(string text, bool windows, bool encrypt)
    {
        DatabaseConnection connection = ConnectionStringReader.Read(text).Connection!;
        Assert.Equal((windows, encrypt, false), (connection.UseWindowsSignIn, connection.Encrypt, connection.TrustServerCertificate));
    }

    [Fact]
    public void Sqlite_Entra_AndNonsense()
    {
        Assert.Equal((DatabaseKind.Sqlite, @"C:\data\app.db"), (ConnectionStringReader.Read(@"Data Source=C:\data\app.db;Cache=Shared").Connection!.Kind, ConnectionStringReader.Read(@"Data Source=C:\data\app.db").Connection!.FilePath));
        Assert.Contains("Entra", ConnectionStringReader.Read("Server=a;Authentication=Active Directory Default").Notice, StringComparison.Ordinal);
        foreach (string? text in new[] { null, "", "hello", "Password=hunter2", "Server='a;Password=hunter2" })
        {
            ConnectionStringResult read = ConnectionStringReader.Read(text);
            Assert.Null(read.Connection);
            Assert.DoesNotContain("hunter2", read.Notice, StringComparison.Ordinal);
        }
    }
}

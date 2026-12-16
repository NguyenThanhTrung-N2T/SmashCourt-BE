using SmashCourt_BE.Services.Deposit;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services.Deposit;

/// <summary>
/// Panel "Nhật ký quyết định cọc" của dashboard vận hành lọc log BE theo chuỗi đánh dấu: đổi chuỗi ở một phía mà quên phía kia thì panel trống.
/// </summary>
[Trait("Category", TestCategories.Configuration)]
[Trait("Catalog", "OB-BE-1")]
public class DepositJournalDashboardTests
{
    [Fact]
    public void Dashboard_FiltersOnTheSameMarkerTheBackendWrites()
    {
        var dashboards = File.ReadAllLines(Path.Combine(RepoRoot(), "deploy", "grafana", "dashboards.py"));

        Assert.Contains($"DEPOSIT_JOURNAL_MARKER = \"{DepositJournal.Marker}\"", dashboards.Select(line => line.Trim()));
        Assert.Contains(dashboards, line => line.Contains("|= \"{DEPOSIT_JOURNAL_MARKER}\"", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SmashCourt-BE.csproj")))
                return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục SmashCourt-BE (chứa SmashCourt-BE.csproj).");
    }
}

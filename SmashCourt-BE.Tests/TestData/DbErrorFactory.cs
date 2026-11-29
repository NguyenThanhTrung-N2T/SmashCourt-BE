using System.Net.Sockets;
using Npgsql;

namespace SmashCourt_BE.Tests.TestData;

/// <summary>Lỗi DB dựng đúng như Npgsql và EF ném ra khi Neon hoặc mạng cắt kết nối (log thật ngày 28/11), và lỗi không tạm thời để đối chứng.</summary>
internal static class DbErrorFactory
{
    // Npgsql: "Exception while reading from stream" bọc IOException bọc SocketException 10054
    public static NpgsqlException ConnectionReset() =>
        new("Exception while reading from stream",
            new IOException("Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host.",
                new SocketException(10054)));

    // EF (NpgsqlExecutionStrategy không thử lại) bọc lỗi tạm thời trong InvalidOperationException
    public static InvalidOperationException ConnectionResetWrappedByEf() =>
        new("An exception has been raised that is likely due to a transient failure.", ConnectionReset());

    // Lỗi do dữ liệu, chạy lại cũng không khỏi
    public static PostgresException UniqueViolation() =>
        new("duplicate key value violates unique constraint", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);
}

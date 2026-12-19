using Npgsql;

namespace SmashCourt_BE.Helpers
{
    /// <summary>
    /// Nhận biết lỗi kết nối DB tạm thời (Neon hoặc mạng cắt kết nối) cho các job nền: lượt sau chạy lại được nên chỉ ghi Warning ngắn,
    /// riêng thao tác chạy lại an toàn (xóa theo hạn) thì thử lại một lần ngay trong lượt.
    /// </summary>
    public static class TransientDbHelper
    {
        public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

        // EF bọc lỗi của Npgsql trong InvalidOperationException nên phải xét cả chuỗi InnerException
        public static bool IsTransient(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is NpgsqlException { IsTransient: true })
                    return true;
            }
            return false;
        }

        // Câu ngắn của lỗi gốc (VD "An existing connection was forcibly closed by the remote host.") để ghi log thay cho cả stack
        public static string Describe(Exception exception) => exception.GetBaseException().Message;

        // Chạy lại một lần sau RetryDelay khi lỗi kết nối tạm thời; chỉ dùng cho thao tác chạy lại không đổi kết quả. Lỗi khác ném ra ngay
        public static async Task<T> RetryOnceAsync<T>(
            Func<Task<T>> action, TimeProvider timeProvider, ILogger logger, string job)
        {
            try
            {
                return await action();
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                logger.LogWarning("[{Job}] Mất kết nối DB tạm thời ({Error}); thử lại sau {Seconds} giây",
                    job, Describe(ex), RetryDelay.TotalSeconds);
            }

            await Task.Delay(RetryDelay, timeProvider);
            return await action();
        }

        // Một dòng Warning không kèm stack khi job bỏ lượt vì lỗi kết nối tạm thời
        public static void LogSkippedRun(ILogger logger, string job, Exception exception) =>
            logger.LogWarning("[{Job}] Mất kết nối DB tạm thời ({Error}); bỏ qua lượt này, lượt sau tự chạy lại",
                job, Describe(exception));
    }
}

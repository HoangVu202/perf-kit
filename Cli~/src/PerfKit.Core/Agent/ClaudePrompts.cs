namespace PerfKit.Cli.Agent
{
    public enum AnalysisKind { Session, Memory, Comparison }

    /// <summary>Vietnamese prompts for the read-only Claude Code analysis runs.</summary>
    public static class ClaudePrompts
    {
        public const string MemorySavingsAsk =
            "Chỉ ra phần memory còn giảm được: object/asset thừa, trùng lặp, đã load nhưng không dùng ở màn đang chụp, cấu hình import chưa tối ưu, " +
            "object tạo lúc chạy không được giải phóng. Bảng \"Vấn đề\" trong report chỉ là ứng viên theo quy tắc: với từng vấn đề, kiểm tra lại xem có đúng không " +
            "(bỏ những mục không đúng và nói vì sao), chỉ ra đúng chỗ (đường dẫn asset, prefab / scene / script nào load nó, thuộc màn / tính năng / event nào), " +
            "cách sửa cụ thể (giá trị import trong file .meta nào, hoặc sửa code ở file:dòng nào) và độ tin cậy Chắc chắn / Nghi ngờ (thiếu gì để chắc chắn); " +
            "mỗi mục ghi số MB hiện tại và số MB ước tính giảm được, kết thúc bằng bảng tổng số MB giảm được chắc chắn";

        /// <param name="skillInSystemPrompt">The skill is not installed in the working directory and travels in the system prompt.</param>
        /// <param name="rootCauseInSystemPrompt">Same for finding-root-cause.</param>
        public static string Build(AnalysisKind kind, string sessionDir, string? baselineDir, bool hasRepo, bool skillInSystemPrompt = false,
            bool rootCauseInSystemPrompt = false)
        {
            var lines = new List<string>
            {
                skillInSystemPrompt
                    ? "Làm theo hướng dẫn của skill perfkit-analysis có sẵn trong system prompt (không cần tìm skill) để đọc và diễn giải kết quả PerfKit."
                    : "Dùng skill perfkit-analysis để đọc và diễn giải kết quả PerfKit.",
            };
            switch (kind)
            {
                case AnalysisKind.Session:
                    lines.Add($"Phân tích TOÀN BỘ hiệu năng của phiên đo tại: {sessionDir}");
                    lines.Add("Đọc digest.md và analysis.json trong thư mục đó, rồi đi lần lượt các phần:");
                    lines.Add("1. Tổng quan: FPS và frame time so với mục tiêu; nút thắt chính là main thread (CPU), render thread hay GPU " +
                              "(trên Android, render thread \"chờ main thread\" lớn chưa chắc là CPU nghẽn: so GPU ms với frame time và phần main thread làm việc thật). " +
                              "Trước tiên kiểm tra FPS có bị khoá do tần số màn hình không khớp với FPS mục tiêu không (session.refreshRateHz không chia hết cho targetFrameRate, " +
                              "ví dụ game 60 FPS trên màn 90 Hz chỉ chạy 45 FPS): nếu có thì ghi rõ \"FPS bị khoá do tần số màn hình không khớp\", cách sửa (KitDisplayRefresh) " +
                              "và không coi FPS thấp đó là vấn đề CPU / GPU.");
                    lines.Add("2. Độ mượt: Jank / BigJank / Stutter (cách tính PerfDog) theo phiên và theo step, rồi hitch và freeze: marker tốn nhất, sự kiện game gần nhất, nguyên nhân.");
                    lines.Add("3. CPU theo hạng mục (scripts, UI, animation, physics, loading) và GC alloc mỗi frame.");
                    lines.Add("4. Render / GPU: draw call, SetPass, overdraw, độ phân giải, shader.");
                    lines.Add("5. Ổn định và nhiệt: lỗi C#, freeze/ANR, nhiệt độ pin, hạ xung.");
                    lines.Add("6. Memory: tóm tắt xu hướng và tối đa 3 mục giảm được lớn nhất (bảng chi tiết dành cho phân tích memory riêng); " +
                              "với mỗi mục phải kiểm tra lại có đúng không, chỉ ra đúng asset / prefab / script nào, cách sửa và độ tin cậy Chắc chắn / Nghi ngờ.");
                    lines.Add(rootCauseInSystemPrompt
                        ? "Khi đã xác định nút thắt, tìm nguyên nhân theo skill finding-root-cause có sẵn trong system prompt (GPU: đọc bảng \"Tìm nguyên nhân GPU\" nếu phiên có chạy kịch bản tắt từng thứ; nếu chưa có thì đề xuất chạy nó)."
                        : "Khi đã xác định nút thắt, dùng skill finding-root-cause để tìm nguyên nhân (GPU: đọc bảng \"Tìm nguyên nhân GPU\" nếu phiên có chạy kịch bản tắt từng thứ; nếu chưa có thì đề xuất chạy nó).");
                    break;
                case AnalysisKind.Memory:
                    lines.Add($"Phân tích bộ nhớ của phiên đo tại: {sessionDir}");
                    lines.Add("Đọc digest.md, analysis.json và các file snapshots/*.memory.json trong thư mục đó theo mục \"Memory: what can still be cut\" của skill (không đọc nguyên file .memory.json, dùng Grep).");
                    lines.Add(MemorySavingsAsk + ".");
                    break;
                case AnalysisKind.Comparison:
                    lines.Add($"So sánh phiên đo tại: {sessionDir}");
                    lines.Add($"với phiên baseline tại: {baselineDir}");
                    lines.Add("Đọc digest.md và analysis.json của cả hai phiên, nêu rõ chỉ số nào tốt lên hoặc xấu đi.");
                    break;
            }
            lines.Add("Làm việc theo chế độ chỉ đọc, không sửa file nào và không chạy perfkit snapshot.");
            lines.Add(hasRepo
                ? "Bạn đang ở thư mục mã nguồn game, có thể đọc code để chỉ ra chỗ cần sửa."
                : "Hiện không có mã nguồn game nên không có code để đối chiếu; chỉ dựa vào dữ liệu đo và tên asset.");
            lines.Add(kind == AnalysisKind.Session
                ? "Trả lời bằng tiếng Việt: tóm tắt từng phần ở trên (phần nào ổn thì nói ngắn), rồi một danh sách cách sửa chung xếp theo tác động lên FPS / độ mượt (lớn nhất trước), mỗi mục chỉ rõ đường dẫn file/asset liên quan."
                : "Trả lời bằng tiếng Việt: danh sách các cách sửa xếp theo mức ưu tiên (tác động lớn nhất trước), mỗi mục chỉ rõ đường dẫn file/asset liên quan.");
            return string.Join('\n', lines);
        }
    }
}

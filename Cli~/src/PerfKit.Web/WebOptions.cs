namespace PerfKit.Web;

public sealed record WebOptions(int Port, bool NoBrowser, string? PerfDataDir)
{
    public const int DefaultPort = 7720;

    public static WebOptions Parse(string[] args)
    {
        int port = DefaultPort;
        bool noBrowser = false;
        string? perfData = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out port) || port < 1024 || port > 65535)
                        throw new ArgumentException("Tham số không hợp lệ: --port (cần số từ 1024 đến 65535)");
                    break;
                case "--no-browser":
                    noBrowser = true;
                    break;
                case "--perf-data":
                    if (i + 1 >= args.Length)
                        throw new ArgumentException("Tham số không hợp lệ: --perf-data (thiếu thư mục)");
                    perfData = args[++i];
                    break;
                default:
                    throw new ArgumentException($"Tham số không hợp lệ: {args[i]}");
            }
        }
        return new WebOptions(port, noBrowser, perfData);
    }
}

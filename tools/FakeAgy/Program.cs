using System;
using System.Globalization;

namespace FakeAgy
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            bool isUsageJson = args != null
                && args.Length == 2
                && string.Equals(args[0], "usage", StringComparison.Ordinal)
                && string.Equals(args[1], "--json", StringComparison.Ordinal);

            if (!isUsageJson)
            {
                Console.Error.WriteLine("unknown command");
                return 2;
            }

            DateTime nowUtc = DateTime.UtcNow;
            string weeklyReset = nowUtc.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string fiveHourReset = nowUtc.AddHours(2).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

            string json =
                "{\n" +
                "  \"conversation_id\": \"\",\n" +
                "  \"status\": \"SUCCESS\",\n" +
                "  \"response\": \"Quota report\",\n" +
                "  \"usage\": {\n" +
                "    \"input_tokens\": 0,\n" +
                "    \"output_tokens\": 0,\n" +
                "    \"thinking_tokens\": 0,\n" +
                "    \"cache_read_tokens\": 0,\n" +
                "    \"total_tokens\": 0\n" +
                "  },\n" +
                "  \"command\": {\n" +
                "    \"name\": \"usage\",\n" +
                "    \"data\": {\n" +
                "      \"description\": \"Models share limits\",\n" +
                "      \"groups\": [\n" +
                "        {\n" +
                "          \"name\": \"Gemini Models\",\n" +
                "          \"description\": \"Gemini models\",\n" +
                "          \"buckets\": [\n" +
                "            {\n" +
                "              \"id\": \"gemini-weekly\",\n" +
                "              \"name\": \"Weekly Limit Remaining\",\n" +
                "              \"description\": \"Weekly limit\",\n" +
                "              \"window\": \"weekly\",\n" +
                "              \"remaining_fraction\": 0.62,\n" +
                "              \"reset_time\": \"" + weeklyReset + "\"\n" +
                "            },\n" +
                "            {\n" +
                "              \"id\": \"gemini-5h\",\n" +
                "              \"name\": \"Five Hour Limit Remaining\",\n" +
                "              \"description\": \"5-hour limit\",\n" +
                "              \"window\": \"5h\",\n" +
                "              \"remaining_fraction\": 0.88,\n" +
                "              \"reset_time\": \"" + fiveHourReset + "\"\n" +
                "            }\n" +
                "          ]\n" +
                "        },\n" +
                "        {\n" +
                "          \"name\": \"Claude and GPT models\",\n" +
                "          \"description\": \"Third-party models\",\n" +
                "          \"buckets\": [\n" +
                "            {\n" +
                "              \"id\": \"3p-weekly\",\n" +
                "              \"name\": \"Weekly Limit Remaining\",\n" +
                "              \"description\": \"Weekly limit\",\n" +
                "              \"window\": \"weekly\",\n" +
                "              \"remaining_fraction\": 0.41,\n" +
                "              \"reset_time\": \"" + weeklyReset + "\"\n" +
                "            },\n" +
                "            {\n" +
                "              \"id\": \"3p-5h\",\n" +
                "              \"name\": \"Five Hour Limit Remaining\",\n" +
                "              \"description\": \"5-hour limit\",\n" +
                "              \"window\": \"5h\",\n" +
                "              \"remaining_fraction\": 0.97,\n" +
                "              \"reset_time\": \"" + fiveHourReset + "\"\n" +
                "            }\n" +
                "          ]\n" +
                "        }\n" +
                "      ]\n" +
                "    }\n" +
                "  }\n" +
                "}";

            Console.Out.WriteLine(json);
            return 0;
        }
    }
}

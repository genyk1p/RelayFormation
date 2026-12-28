using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RelayFormation.Run
{
    /// <summary>What Kerbalism tells the player: its messages of a warning and worse (a failure, a storm, a lost link, charge or supplies that run out) and
    /// how long a storm lasts. Found by name; without Kerbalism — nothing.</summary>
    internal static class Kerbalism
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static bool looked, warned;
        static Assembly assembly;
        static FieldInfo logs, title, text;
        static string relax;
        /// <summary>The last message seen: the list is cut from its start, only the object itself tells the place.</summary>
        static object last;

        static void Look()
        {
            if (looked) return;
            looked = true;
            Type message = null;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                message = a.assembly?.GetType("KERBALISM.Message", false);
                if (message == null) continue;
                assembly = a.assembly;
                break;
            }
            if (message == null) return;
            try
            {
                logs = message.GetField("all_logs", Any);
                var one = message.GetNestedType("MessageObject", Any);
                title = one?.GetField("title", Any);
                text = one?.GetField("msg", Any);
                if (logs == null || title == null || text == null) throw new MissingMemberException("Message.all_logs, title or msg");
                relax = Local("Message_RELAX");
            }
            catch (Exception e)
            {
                logs = null;
                Log.Warning($"Kerbalism's messages are not read, a failure during a burn will not stop the formation: {e.Message}");
            }
        }

        static string Local(string name)
        {
            var t = assembly.GetType("KERBALISM.Local", false);
            return (t?.GetField(name, Any)?.GetValue(null) ?? t?.GetProperty(name, Any)?.GetValue(null, null)) as string;
        }

        static IList Messages()
        {
            Look();
            return logs?.GetValue(null) as IList;
        }

        /// <summary>From here on: what was said before does not count.</summary>
        public static void Forget()
        {
            var all = Messages();
            last = all != null && all.Count > 0 ? all[all.Count - 1] : null;
        }

        /// <summary>The newest message that asks for the player since the last look, its words without the marks; null — none.</summary>
        public static string News()
        {
            var all = Messages();
            if (all == null || all.Count == 0) return null;
            string news = null;
            for (int i = all.Count - 1; i >= 0 && all[i] != last; i--)
            {
                string head = title.GetValue(all[i]) as string;   // only a message with a severity has it
                if (string.IsNullOrEmpty(head) || !string.IsNullOrEmpty(relax) && head.Contains(relax)) continue;
                news = news ?? Plain(text.GetValue(all[i]) as string);
            }
            last = all[all.Count - 1];
            return news;
        }

        static string Plain(string s) => Regex.Replace(Regex.Replace(s ?? "", "<[^>]*>", ""), @"\s+", " ").Trim();

        /// <summary>For how long yet a storm deafens a ship, s; 0 — there is none.</summary>
        public static double Storm(Vessel v, double now)
        {
            Look();
            if (assembly == null) return 0;
            try
            {
                var affecting = assembly.GetType("KERBALISM.Storm", false)?.GetMethods(Any)
                    .FirstOrDefault(m => m.Name == "GetAffectingStorms" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Vessel));
                if (affecting == null) throw new MissingMethodException("Storm.GetAffectingStorms(Vessel)");
                if (!(affecting.Invoke(null, new object[] { v }) is IEnumerable storms)) return 0;
                double left = 0;
                foreach (object pair in storms)
                {
                    object storm = pair.GetType().GetProperty("Value")?.GetValue(pair, null);
                    if (storm == null || Number(storm, "storm_state") != 2) continue;
                    left = Math.Max(left, Number(storm, "storm_time") + Number(storm, "storm_duration") - now);
                }
                return left;
            }
            catch (Exception e)
            {
                if (!warned) Log.Warning($"Kerbalism's storms are not read, a relay deaf in one only «has no link»: {e.Message}");
                warned = true;
                return 0;
            }
        }

        static double Number(object o, string field) => Convert.ToDouble(o.GetType().GetField(field, Any).GetValue(o));
    }
}

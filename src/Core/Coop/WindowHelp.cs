using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>"How co-op works": the short panel a new player sees in the window, and the Help button brings back.</summary>
    public static class HelpText
    {
        public const string Title = "How co-op works", Done = "Got it";

        /// <summary>Opened by itself only for a player who has never hosted, joined or pressed "Got it", and never in a test run.</summary>
        public static bool ShowByItself(bool seen, int joinedBefore, bool inSession, bool testRun) { return !seen && joinedBefore == 0 && !inSession && !testRun; }

        /// <param name="place">"hospital", "museum"</param>
        /// <param name="chat">the chat key, "" = only Enter</param>
        /// <param name="ping">"" or "none" = switched off; the same for look</param>
        public static List<string> Lines(string place, string window, string chat, string ping, string look)
        {
            string keys = "Keys: " + Name(window) + " this window, " + (KeyNames.IsNone(chat) ? "Enter" : Name(chat)) + " chat";
            if (!KeyNames.IsNone(ping)) keys += ", " + Name(ping) + " show a spot";
            if (!KeyNames.IsNone(look)) keys += ", " + Name(look) + " look at it";
            return new List<string>
            {
                "One player hosts. Their save is the game you all play.",
                "The others press Join and get the host's " + place + ".",
                "Everyone needs the same game and mod version.",
                "What you do is a request: the host's game decides.",
                "Joining does not touch your own saves.",
                keys + ".",
            };
        }

        static string Name(string key) { return KeyNames.Label(key) ?? key; }
    }

    /// <summary>Ready messages, one click each. They go out as ordinary chat, so the host's limit and cleaning apply.</summary>
    public static class QuickChat
    {
        public static readonly string[] Messages = { "Look at my ping", "Can you pause?", "Ready", "One moment", "We're short of money", "Nice!" };

        /// <summary>Sends message n; "Look at my ping" pings first when there is a spot to show (<paramref name="ping"/>, null = none known). False when chat is not connected.</summary>
        public static bool Send(int n, Func<bool> ping, Func<string, bool> chat)
        {
            if (n < 0 || n >= Messages.Length) return false;
            if (n == 0 && ping != null) ping();
            return chat(Messages[n]);
        }
    }
}

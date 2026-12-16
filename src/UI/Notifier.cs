// Jobs & Gigs: native feed messages queued via NotifyQueue and held while the pause gate is closed.
using System.Collections.Generic;
using GTA;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public sealed class Notifier
    {
        private readonly NotifyQueue _queue = new NotifyQueue();

        /// <summary>True while paused (mission, cutscene, character switch): queued messages wait.</summary>
        public bool Hold;

        public void Clear() { _queue.Clear(); }

        public void Send(NoteKind kind, string picture, string sender, string subject, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            _queue.Enqueue(new Note
            {
                Kind = kind,
                Picture = string.IsNullOrEmpty(picture) ? "CHAR_DEFAULT" : picture,
                Sender = sender ?? "",
                Subject = subject ?? "",
                Message = message
            }, Game.GameTime);
        }

        /// <summary>Immediate feed message for direct replies to the player's own menu or test actions.</summary>
        public static void Post(string picture, string sender, string subject, string message)
        {
            string pic = string.IsNullOrEmpty(picture) ? "CHAR_DEFAULT" : picture;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "CELL_EMAIL_BCON");
            List<string> pieces = NotifyQueue.Pieces(message ?? "", 99, 10);
            for (int i = 0; i < pieces.Count; i++)
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, pieces[i]);
            Function.Call<int>(Hash.END_TEXT_COMMAND_THEFEED_POST_MESSAGETEXT, pic, pic, false, 1, sender ?? "", subject ?? "");
        }

        /// <summary>A plain one-line feed note with no picture or sender, like the game's own short notices.</summary>
        public static void PostLine(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "CELL_EMAIL_BCON");
            List<string> pieces = NotifyQueue.Pieces(message, 99, 10);
            for (int i = 0; i < pieces.Count; i++)
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, pieces[i]);
            Function.Call<int>(Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, false, false);
        }

        public void Update()
        {
            if (Hold) return;
            Note n = _queue.Next(Game.GameTime);
            if (n != null) Post(n.Picture, n.Sender, n.Subject, n.Message);
        }
    }
}

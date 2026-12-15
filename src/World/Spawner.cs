// Jobs & Gigs: non-blocking model and animation dictionary loader with strict 5 s timeout.
// Never uses Script.Wait/Yield and never creates an entity from an unloaded model (AGENTS.md).
using System;
using GTA;
using GTA.Native;

namespace JobsAndGigs.World
{
    public enum LoadStatus
    {
        Idle,
        Loading,
        Ready,
        Failed
    }

    public sealed class ModelRequest
    {
        public const int TimeoutMs = 5000;

        private Model _model;
        private int _startedAt;
        private bool _active;

        public Model Model { get { return _model; } }

        public bool Begin(string modelName)
        {
            Cancel();
            if (string.IsNullOrEmpty(modelName)) return false;
            _model = new Model(modelName);
            if (!_model.IsValid) return false;
            _model.Request();
            _startedAt = Game.GameTime;
            _active = true;
            return true;
        }

        public LoadStatus Poll()
        {
            if (!_active) return LoadStatus.Idle;
            if (_model.IsLoaded) return LoadStatus.Ready;
            if (Game.GameTime - _startedAt >= TimeoutMs)
            {
                Cancel();
                return LoadStatus.Failed;
            }
            return LoadStatus.Loading;
        }

        public void ReleaseModel()
        {
            if (_active)
            {
                try { _model.MarkAsNoLongerNeeded(); } catch { }
                _active = false;
            }
        }

        public void Cancel()
        {
            ReleaseModel();
        }
    }

    public sealed class AnimRequest
    {
        public const int TimeoutMs = 5000;

        private string _dict;
        private int _startedAt;
        private bool _active;

        public string Dict { get { return _dict; } }

        public bool Begin(string dict)
        {
            Cancel();
            if (string.IsNullOrEmpty(dict)) return false;
            _dict = dict;
            Function.Call(Hash.REQUEST_ANIM_DICT, dict);
            _startedAt = Game.GameTime;
            _active = true;
            return true;
        }

        public LoadStatus Poll()
        {
            if (!_active) return LoadStatus.Idle;
            if (Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, _dict)) return LoadStatus.Ready;
            if (Game.GameTime - _startedAt >= TimeoutMs)
            {
                Cancel();
                return LoadStatus.Failed;
            }
            return LoadStatus.Loading;
        }

        public void Cancel()
        {
            if (_active && !string.IsNullOrEmpty(_dict))
            {
                try { Function.Call(Hash.REMOVE_ANIM_DICT, _dict); } catch { }
            }
            _active = false;
            _dict = null;
        }
    }
}

// Jobs & Gigs: something the player carries: a box in both hands, or a bag or case in one hand.
// If the model or animation can't load, the step still works without it.
using GTA;
using GTA.Math;
using GTA.Native;

namespace JobsAndGigs.World
{
    public sealed class Carry
    {
        private const string BoxDict = "anim@heists@box_carry@";
        private readonly ModelRequest _model = new ModelRequest();
        private readonly AnimRequest _anim = new AnimRequest();
        private Prop _prop;
        private bool _active, _twoHands, _pending, _wasRagdoll, _down;

        public bool Active { get { return _active; } }

        public void Begin(string model, bool twoHands)
        {
            _active = true;
            _twoHands = twoHands;
            _pending = _model.Begin(model);
            if (twoHands) _anim.Begin(BoxDict);
        }

        /// <summary>Picks up a prop that is already in the world (a bag on the kerb).</summary>
        public void Adopt(Prop prop, Ped ped)
        {
            _active = true;
            _twoHands = false;
            _prop = prop;
            Attach(ped);
        }

        /// <summary>Call every tick while carrying. Returns true when the player has just been knocked over.</summary>
        public bool Update(Ped ped, Registry reg)
        {
            if (!_active) return false;
            if (_pending)
            {
                LoadStatus st = _model.Poll();
                if (st == LoadStatus.Ready && reg.CanSpawnProp)
                {
                    _prop = GTA.World.CreateProp(_model.Model, ped.Position, false, false);
                    if (_prop != null && _prop.Exists()) { reg.TrackProp(_prop); Attach(ped); }
                }
                if (st != LoadStatus.Loading) { _model.ReleaseModel(); _pending = false; }
            }
            bool inVeh = ped.IsInVehicle();
            if (_prop != null && _prop.Exists() && _prop.IsVisible == inVeh) _prop.IsVisible = !inVeh;

            bool rag = ped.IsRagdoll;
            bool knocked = rag && !_wasRagdoll;
            if (!rag && _wasRagdoll && !_down) Attach(ped);
            _wasRagdoll = rag;

            if (_twoHands && !rag && !inVeh && _anim.Poll() == LoadStatus.Ready
                && !Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, ped, BoxDict, "idle", 3))
                Function.Call(Hash.TASK_PLAY_ANIM, ped, BoxDict, "idle", 4.0f, -4.0f, -1, 49, 0.0f, false, false, false);
            return knocked;
        }

        /// <summary>Stands the item on the ground while both hands are needed.</summary>
        public void PutDown(Vector3 at)
        {
            if (_down || _prop == null || !_prop.Exists()) return;
            _down = true;
            Function.Call(Hash.DETACH_ENTITY, _prop, true, true);
            _prop.Position = at;
            _prop.Rotation = Vector3.Zero;
            Function.Call(Hash.PLACE_OBJECT_ON_GROUND_PROPERLY, _prop);
            _prop.IsPositionFrozen = true;
        }

        public void PickUp(Ped ped)
        {
            if (!_down) return;
            _down = false;
            if (_prop == null || !_prop.Exists()) return;
            _prop.IsPositionFrozen = false;
            Attach(ped);
        }

        private void Attach(Ped ped)
        {
            if (_prop == null || !_prop.Exists()) return;
            int bone = Function.Call<int>(Hash.GET_PED_BONE_INDEX, ped, _twoHands ? 28422 : 57005);
            if (_twoHands)
                Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, _prop, ped, bone, 0f, 0f, 0f, 0f, 0f, 0f, true, true, false, true, 2, true);
            else
                Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, _prop, ped, bone, 0.14f, 0.02f, -0.02f, 0f, 270f, 60f, true, true, false, true, 2, true);
        }

        /// <summary>Puts the item down at a spot, or removes it when putAt is null (loaded into the vehicle).</summary>
        public void End(Ped ped, Registry reg, Vector3? putAt)
        {
            if (_active && _twoHands && ped != null && ped.Exists()) Function.Call(Hash.STOP_ANIM_TASK, ped, BoxDict, "idle", 3.0f);
            if (_prop != null)
            {
                if (putAt.HasValue && _prop.Exists())
                {
                    Function.Call(Hash.DETACH_ENTITY, _prop, true, true);
                    _prop.Position = putAt.Value;
                    reg.Release(_prop);
                }
                else reg.Despawn(_prop);
            }
            _prop = null;
            _active = _pending = _wasRagdoll = _down = false;
            _model.Cancel();
            _anim.Cancel();
        }
    }
}

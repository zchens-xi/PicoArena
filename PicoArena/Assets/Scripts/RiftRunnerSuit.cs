using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PicoArena
{
    // Presentation-only companion instantiated from the training root's own prefab.
    // Authored surface weights use the already-imported animation bones. The core,
    // placement, attack timer, hit sphere and health are all owned by the old game.
    public sealed class RiftRunnerSuit : MonoBehaviour
    {
        private Mesh ownedMesh;
        private Material ownedInk;
        private SkinnedMeshRenderer skin;
        private MaterialPropertyBlock properties;
        static readonly int Charge=Shader.PropertyToID("_Anticipate");
        private float lastCharge=-1;
        internal static bool TryFit(Transform body,GameObject rig)
        {
            var prefab=Resources.Load<GameObject>("Practice/RiftRunnerSuit");
            var shader=Resources.Load<Shader>("RiftRunnerCeramic");
            if(!prefab || !shader || !rig || !rig.GetComponentInChildren<Animation>(true))return false;
            var suit=Instantiate(prefab,body,false).GetComponent<RiftRunnerSuit>();
            if(suit && suit.Bind(body,rig,shader))return true;
            if(suit)FreeGenerated(suit.gameObject);
            return false;
        }
        private bool Bind(Transform body,GameObject model,Shader shader){
            properties=new MaterialPropertyBlock(); // Unity graphics objects must be created on the main thread.
            var byName=new Dictionary<string,Transform>();
            foreach(var t in model.GetComponentsInChildren<Transform>(true)){
                // Imported model includes render nodes with names identical to bones.
                if(t.GetComponent<Renderer>() || byName.ContainsKey(t.name))continue;
                byName[t.name]=t;
            }
            var names=new [] {"Torso","Head","Hips","Shoulder.L","UpperArm.L","LowerArm.L","Palm2.L","UpperLeg.L","LowerLeg.L","Foot.L",
                "Shoulder.R","UpperArm.R","LowerArm.R","Palm2.R","UpperLeg.R","LowerLeg.R","Foot.R"};
            Transform[] bones=new Transform[names.Length];
            for(int i=0;i<names.Length;i++){if(!byName.TryGetValue(names[i],out bones[i]))return false;}
            // The body-local rest skin has a footwear datum at y=0 and the mask within the original 1.74 m envelope.
            var bind=new Matrix4x4[bones.Length];for(int i=0;i<bones.Length;i++)bind[i]=bones[i].worldToLocalMatrix*transform.localToWorldMatrix;
            Vector3 BonePos(int i)=>body.InverseTransformPoint(bones[i].position);
            var g=new RiftRunnerGeometry();g.Head(1);g.Torso(0);g.Hip(2);
            for(int t=0;t<2;t++){int i=3+t*7;int sign=t==0?-1:1;
                g.Arm(sign,i,i+1,i+2,BonePos(i+1),BonePos(i+2),BonePos(i+3));
                g.Leg(sign,i+4,i+5,i+6,BonePos(i+5),BonePos(i+6));}
            ownedMesh=g.Finish(bind);ownedInk=new Material(shader){name="ARC-03 / ceramic inks"};
            skin=gameObject.AddComponent<SkinnedMeshRenderer>();skin.sharedMesh=ownedMesh;skin.sharedMaterial=ownedInk;
            skin.bones=bones;skin.rootBone=body;skin.quality=SkinQuality.Bone1;
            skin.localBounds=new Bounds(new Vector3(0,.96f,0),new Vector3(2.4f,2.5f,2.4f));
            skin.shadowCastingMode=ShadowCastingMode.Off;skin.receiveShadows=false;skin.updateWhenOffscreen=false;
            foreach(var r in model.GetComponentsInChildren<Renderer>(true)){r.enabled=false;if(r is SkinnedMeshRenderer sk)sk.updateWhenOffscreen=false;}
            SetCharge(0);return true;
        }
        internal void SetCharge(float ratio){
            ratio=Mathf.Clamp01(ratio);
            if(!skin || Mathf.Abs(ratio-lastCharge)<.01f)return;
            lastCharge=ratio;skin.SetBlendShapeWeight(0,ratio*100f);skin.GetPropertyBlock(properties);properties.SetFloat(Charge,ratio);skin.SetPropertyBlock(properties);
        }
        private static void FreeGenerated(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }
        private void OnDestroy(){FreeGenerated(ownedMesh);FreeGenerated(ownedInk);}
    }
}

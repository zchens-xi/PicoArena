using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class RiftRunnerSuitTests
    {
        private GameObject body;
        [TearDown] public void After(){if(body)Object.DestroyImmediate(body);}

        [Test]
        public void PracticeRig_ReusesClipsAndBonesWithoutAddingColliders()
        {
            body=new GameObject("test rig");var asset=Resources.Load<GameObject>("Practice/TrainingOpponent");
            var model=Object.Instantiate(asset,body.transform,false);var anim=model.GetComponentInChildren<Animation>(true);
            var clips=anim.Cast<AnimationState>().Select(c=>c.name+":"+c.length).ToArray();
            var colliders=body.GetComponentsInChildren<Collider>(true).Length;
            var nodes=model.GetComponentsInChildren<Transform>(true);
            Assert.IsTrue(RiftRunnerSuit.TryFit(body.transform,model));
            CollectionAssert.AreEqual(clips,anim.Cast<AnimationState>().Select(c=>c.name+":"+c.length).ToArray());
            CollectionAssert.AreEqual(nodes,model.GetComponentsInChildren<Transform>(true));
            Assert.AreEqual(colliders,body.GetComponentsInChildren<Collider>(true).Length);
            Assert.IsFalse(model.GetComponentsInChildren<Renderer>(true).Any(x=>x.enabled));
            var skin=body.GetComponentInChildren<RiftRunnerSuit>().GetComponent<SkinnedMeshRenderer>();
            Assert.AreEqual(1,skin.sharedMaterials.Length);Assert.AreEqual(1,skin.sharedMesh.subMeshCount);
            Assert.AreEqual(17,skin.bones.Length); Assert.IsTrue(skin.bones.All(b=>b.IsChildOf(model.transform)));
            Assert.LessOrEqual(skin.sharedMesh.GetIndexCount(0)/3,3200);
            Assert.AreEqual(1,skin.sharedMesh.blendShapeCount);
        }

        [Test]
        public void ChargeChangesGeometryAndPreservesImpactProperty()
        {
            body=new GameObject("test rig");var model=Object.Instantiate(Resources.Load<GameObject>("Practice/TrainingOpponent"),body.transform,false);
            Assert.IsTrue(RiftRunnerSuit.TryFit(body.transform,model));var suit=body.GetComponentInChildren<RiftRunnerSuit>();
            var skin=suit.GetComponent<SkinnedMeshRenderer>();var block=new MaterialPropertyBlock();
            block.SetFloat("_HitFlash",.18f);skin.SetPropertyBlock(block);suit.SetCharge(.73f);
            skin.GetPropertyBlock(block);
            Assert.AreEqual(73,skin.GetBlendShapeWeight(0),.001);
            Assert.AreEqual(.18f,block.GetFloat("_HitFlash"),.001);
            Assert.AreEqual(.73f,block.GetFloat("_Anticipate"),.001);
            var m=skin.sharedMesh;var dx=new Vector3[m.vertexCount];m.GetBlendShapeFrameVertices(0,0,dx,null,null);
            Assert.IsTrue(dx.Any(v=>v.sqrMagnitude>.0025f)); // visible form cue, not colour alone
            suit.SetCharge(0);Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void MissingLegacyRig_FallsBackWithoutAlteringBaseObject()
        {
            body=new GameObject("other");var art=body.AddComponent<MeshRenderer>();var count=body.transform.childCount;
            Assert.IsFalse(RiftRunnerSuit.TryFit(body.transform,body));Assert.IsTrue(art.enabled);
            Assert.AreEqual(count,body.transform.childCount);
        }
    }
}

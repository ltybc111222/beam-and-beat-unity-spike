using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

namespace BeamBeat.Spike
{
    /// <summary>
    /// Герой на стандартном скелете Mixamo (имена костей как у mixamorig без префикса), собранный кодом:
    /// кости в T-позе с пропорциями мужской фигуры Java-версии (actors/Hero.java, MALE), из них Humanoid-аватар
    /// (AvatarBuilder), на костях — тело из примитивов, как в Java («гипсовый манекен»).
    /// Анимации — клипы Mixamo, импортированные как Humanoid (Editor/MixamoImport.cs), через ретаргет:
    /// idle, ходьба и бег смешиваются по скорости (Playables, без ассета контроллера).
    /// Модель-заглушка: настоящая модель со своим скином встанет на те же имена костей, клипы останутся.
    /// Факел ставит симуляция, а не кость руки (как у веба и Java), поэтому рука его пока не держит.
    /// Система героя: лицом к +Z, левый бок к −X, ноги в нуле.
    /// </summary>
    public sealed class HeroRig
    {
        /// <summary>клипы Mixamo в Resources/Mixamo: имя файла без расширения</summary>
        public const string IdleClip = "Breathing Idle";
        public const string WalkClip = "Walking";
        public const string RunClip = "Running";
        /// <summary>скорость, на которой клип ходьбы совпадает с шагом без проскальзывания, м/с (подбирается на глаз)</summary>
        /// <summary>рост героя, м: как у манекена из примитивов и у камеры (HallCamera.HeroHeight)</summary>
        public const float HeroHeight = 1.75f;
        private const float WalkClipSpeed = 1.35f;
        private const float RunClipSpeed = 3.6f;

        private static readonly Color Plaster = new Color(0.6f, 0.58f, 0.54f);

        public Transform Root { get; private set; }
        public bool Animated { get; private set; }

        private readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
        private PlayableGraph graph;
        private AnimationMixerPlayable mixer;
        private AnimationClipPlayable walk;
        private AnimationClipPlayable run;
        private bool hasRun;
        private float speedSmoothed;

        // ---- скелет: имя, родитель, положение в T-позе (м) ----
        private static readonly (string name, string parent, Vector3 pos)[] Skeleton =
        {
            ("Hips", null, new Vector3(0f, 0.95f, 0f)),
            ("Spine", "Hips", new Vector3(0f, 1.04f, 0f)),
            ("Spine1", "Spine", new Vector3(0f, 1.16f, 0f)),
            ("Spine2", "Spine1", new Vector3(0f, 1.30f, 0f)),
            ("Neck", "Spine2", new Vector3(0f, 1.50f, 0f)),
            ("Head", "Neck", new Vector3(0f, 1.57f, 0f)),
            ("HeadTop_End", "Head", new Vector3(0f, 1.76f, 0f)),
            ("LeftShoulder", "Spine2", new Vector3(-0.06f, 1.42f, 0f)),
            ("LeftArm", "LeftShoulder", new Vector3(-0.19f, 1.42f, 0f)),
            ("LeftForeArm", "LeftArm", new Vector3(-0.47f, 1.42f, 0f)),
            ("LeftHand", "LeftForeArm", new Vector3(-0.73f, 1.42f, 0f)),
            ("LeftHandEnd", "LeftHand", new Vector3(-0.85f, 1.42f, 0f)),
            ("RightShoulder", "Spine2", new Vector3(0.06f, 1.42f, 0f)),
            ("RightArm", "RightShoulder", new Vector3(0.19f, 1.42f, 0f)),
            ("RightForeArm", "RightArm", new Vector3(0.47f, 1.42f, 0f)),
            ("RightHand", "RightForeArm", new Vector3(0.73f, 1.42f, 0f)),
            ("RightHandEnd", "RightHand", new Vector3(0.85f, 1.42f, 0f)),
            ("LeftUpLeg", "Hips", new Vector3(-0.095f, 0.93f, 0f)),
            ("LeftLeg", "LeftUpLeg", new Vector3(-0.095f, 0.50f, 0.01f)),
            ("LeftFoot", "LeftLeg", new Vector3(-0.095f, 0.08f, 0f)),
            ("LeftToeBase", "LeftFoot", new Vector3(-0.095f, 0.02f, 0.13f)),
            ("LeftToe_End", "LeftToeBase", new Vector3(-0.095f, 0.02f, 0.2f)),
            ("RightUpLeg", "Hips", new Vector3(0.095f, 0.93f, 0f)),
            ("RightLeg", "RightUpLeg", new Vector3(0.095f, 0.50f, 0.01f)),
            ("RightFoot", "RightLeg", new Vector3(0.095f, 0.08f, 0f)),
            ("RightToeBase", "RightFoot", new Vector3(0.095f, 0.02f, 0.13f)),
            ("RightToe_End", "RightToeBase", new Vector3(0.095f, 0.02f, 0.2f)),
        };

        /// <summary>кость Humanoid → кость скелета</summary>
        private static readonly (string human, string bone)[] HumanMap =
        {
            ("Hips", "Hips"), ("Spine", "Spine"), ("Chest", "Spine1"), ("UpperChest", "Spine2"),
            ("Neck", "Neck"), ("Head", "Head"),
            ("LeftShoulder", "LeftShoulder"), ("LeftUpperArm", "LeftArm"), ("LeftLowerArm", "LeftForeArm"), ("LeftHand", "LeftHand"),
            ("RightShoulder", "RightShoulder"), ("RightUpperArm", "RightArm"), ("RightLowerArm", "RightForeArm"), ("RightHand", "RightHand"),
            ("LeftUpperLeg", "LeftUpLeg"), ("LeftLowerLeg", "LeftLeg"), ("LeftFoot", "LeftFoot"), ("LeftToes", "LeftToeBase"),
            ("RightUpperLeg", "RightUpLeg"), ("RightLowerLeg", "RightLeg"), ("RightFoot", "RightFoot"), ("RightToes", "RightToeBase"),
        };

        public static HeroRig Build(Transform parent, Material baseMaterial)
        {
            var rig = new HeroRig();
            var rootGo = new GameObject("HeroRig");
            rig.Root = rootGo.transform;
            rig.Root.SetParent(parent, false);

            // кости в T-позе в системе героя (родитель ещё может быть повёрнут: ставим локально)
            foreach ((string name, string parentName, Vector3 pos) in Skeleton)
            {
                var t = new GameObject(name).transform;
                Transform p = parentName == null ? rig.Root : rig.bones[parentName];
                t.SetParent(p, false);
                t.localPosition = pos - WorldOf(parentName);
                t.localRotation = Quaternion.identity;
                rig.bones[name] = t;
            }

            Avatar avatar = rig.BuildAvatar(rootGo);
            rig.BuildBody(baseMaterial);

            var animator = rootGo.AddComponent<Animator>();
            animator.avatar = avatar;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            rig.Animated = avatar != null && avatar.isValid && avatar.isHuman && rig.BuildGraph(animator);
            if (!rig.Animated)
            {
                // без клипов герой не должен стоять в T-позе: руки вдоль тела
                rig.bones["LeftArm"].localRotation = Quaternion.Euler(0f, 0f, 75f);
                rig.bones["RightArm"].localRotation = Quaternion.Euler(0f, 0f, -75f);
            }
            return rig;
        }

        /// <summary>
        /// Герой из модели со скином (первая модель в Resources/Hero, импорт Humanoid — Editor/HeroImport.cs): те же клипы
        /// Mixamo через Humanoid, рост приводится к height. female — вес морфа женской формы 0..1, если он есть
        /// (ищется морф, в имени которого есть «female»). Нет модели или аватар не человеческий — null.
        /// </summary>
        public static HeroRig BuildFromModel(Transform parent, float height, float female, Material baseMaterial)
        {
            GameObject[] found = Resources.LoadAll<GameObject>("Hero");
            if (found.Length == 0) return null;
            GameObject prefab = found[0];
            string name = prefab.name;
            Material skin = null;
            if (baseMaterial != null)
            {
                // манекен: тот же гипс, что у фигуры из примитивов; текстуры модели не берём
                skin = new Material(baseMaterial) { name = "HeroPlaster" };
                skin.SetColor("_BaseColor", Plaster.gamma);
                skin.SetFloat("_Smoothness", 0.25f);
            }
            GameObject go = Object.Instantiate(prefab, parent, false);
            go.name = "HeroModel";
            Animator animator = go.GetComponentInChildren<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            {
                Debug.LogError("BEAMBEAT ERROR модель героя " + name + " без человеческого аватара: беру манекен из примитивов");
                Object.Destroy(go);
                return null;
            }
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            // рост: по мировой коробке скина в позе привязки. Коробка самой сетки не годится: у модели из 3ds Max
            // сетка лежит в осях Z-вверх с масштабом узла, и её y — это толщина фигуры (рост вышел 0,18 м → ×9,7)
            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>();
            float h = 0f;
            foreach (SkinnedMeshRenderer r in skins) h = Mathf.Max(h, r.bounds.size.y);
            if (h > 0.01f) go.transform.localScale *= height / h;

            foreach (SkinnedMeshRenderer r in skins)
            {
                if (skin != null)
                {
                    var mats = new Material[r.sharedMaterials.Length];
                    for (int i = 0; i < mats.Length; i++) mats[i] = skin;
                    r.sharedMaterials = mats;
                }
                r.updateWhenOffscreen = true;
                Mesh mesh = r.sharedMesh;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string shape = mesh.GetBlendShapeName(i);
                    Debug.Log("BEAMBEAT HERO морф " + i + ": " + shape);
                    if (shape.ToLowerInvariant().Contains("female")) r.SetBlendShapeWeight(i, Mathf.Clamp01(female) * 100f);
                }
            }

            var rig = new HeroRig { Root = go.transform };
            rig.Animated = rig.BuildGraph(animator);
            Debug.Log($"BEAMBEAT HERO модель {name}: рост {h:F2} → {height:F2} м, скинов {skins.Length}, анимация {rig.Animated}");
            return rig;
        }

        /// <summary>положение кости в T-позе (система героя); null — корень</summary>
        private static Vector3 WorldOf(string name)
        {
            if (name == null) return Vector3.zero;
            foreach ((string n, string _, Vector3 pos) in Skeleton)
            {
                if (n == name) return pos;
            }
            return Vector3.zero;
        }

        private Avatar BuildAvatar(GameObject rootGo)
        {
            var human = new HumanBone[HumanMap.Length];
            for (int i = 0; i < HumanMap.Length; i++)
            {
                human[i] = new HumanBone { humanName = HumanMap[i].human, boneName = HumanMap[i].bone };
                human[i].limit.useDefaultValues = true;
            }
            var skeleton = new SkeletonBone[Skeleton.Length + 1];
            skeleton[0] = new SkeletonBone { name = rootGo.name, position = Vector3.zero, rotation = Quaternion.identity, scale = Vector3.one };
            for (int i = 0; i < Skeleton.Length; i++)
            {
                Transform t = bones[Skeleton[i].name];
                skeleton[i + 1] = new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = Vector3.one };
            }
            var desc = new HumanDescription
            {
                human = human,
                skeleton = skeleton,
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                armStretch = 0.05f,
                legStretch = 0.05f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };
            Avatar avatar = AvatarBuilder.BuildHumanAvatar(rootGo, desc);
            avatar.name = "HeroAvatar";
            if (!avatar.isValid || !avatar.isHuman) Debug.LogError("BEAMBEAT ERROR аватар героя не собрался: isValid " + avatar.isValid + ", isHuman " + avatar.isHuman);
            return avatar;
        }

        private static AnimationClip LoadClip(string name)
        {
            foreach (AnimationClip c in Resources.LoadAll<AnimationClip>("Mixamo/" + name))
            {
                if (!c.name.StartsWith("__preview__")) return c;
            }
            return null;
        }

        private bool BuildGraph(Animator animator)
        {
            AnimationClip idleClip = LoadClip(IdleClip), walkClip = LoadClip(WalkClip), runClip = LoadClip(RunClip);
            if (idleClip == null || walkClip == null)
            {
                Debug.LogError("BEAMBEAT ERROR нет клипов Mixamo в Resources/Mixamo (нужны «" + IdleClip + "» и «" + WalkClip + "»): герой без анимации");
                return false;
            }
            Debug.Log($"BEAMBEAT HERO клипы: idle {idleClip.length:F2} с, walk {walkClip.length:F2} с, run {(runClip != null ? runClip.length.ToString("F2") + " с" : "нет")}, humanMotion {walkClip.humanMotion}");
            graph = PlayableGraph.Create("Hero");
            graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            var output = AnimationPlayableOutput.Create(graph, "Hero", animator);
            hasRun = runClip != null;
            mixer = AnimationMixerPlayable.Create(graph, hasRun ? 3 : 2);
            var idle = AnimationClipPlayable.Create(graph, idleClip);
            walk = AnimationClipPlayable.Create(graph, walkClip);
            graph.Connect(idle, 0, mixer, 0);
            graph.Connect(walk, 0, mixer, 1);
            if (hasRun)
            {
                run = AnimationClipPlayable.Create(graph, runClip);
                graph.Connect(run, 0, mixer, 2);
            }
            mixer.SetInputWeight(0, 1f);
            output.SetSourcePlayable(mixer);
            graph.Play();
            return true;
        }

        /// <summary>каждый кадр: speed — скорость героя по полу, м/с</summary>
        public void Tick(float speed, float dt)
        {
            if (!Animated) return;
            // сглаживание: стик дёргает скорость, а смена клипа должна быть плавной (~0,15 с)
            speedSmoothed += (speed - speedSmoothed) * Mathf.Clamp01(dt * 7f);
            float s = speedSmoothed;
            float walkW = Mathf.Clamp01(s / 0.6f);
            float runW = hasRun ? Mathf.Clamp01((s - 2.2f) / 1.0f) : 0f;
            mixer.SetInputWeight(0, 1f - walkW);
            mixer.SetInputWeight(1, walkW * (1f - runW));
            if (hasRun) mixer.SetInputWeight(2, walkW * runW);
            walk.SetSpeed(Mathf.Clamp(s / WalkClipSpeed, 0.5f, 1.6f));
            if (hasRun) run.SetSpeed(Mathf.Clamp(s / RunClipSpeed, 0.6f, 1.4f));
        }

        public void Dispose()
        {
            if (graph.IsValid()) graph.Destroy();
        }

        // ---- тело из примитивов (пропорции MALE из Java) ----

        private void BuildBody(Material baseMaterial)
        {
            var m = new Material(baseMaterial) { name = "HeroPlaster" };
            m.SetColor("_BaseColor", Plaster.gamma);
            m.SetFloat("_Smoothness", 0.25f);

            // ноги: бедро, колено, голень, стопа
            foreach (string s in new[] { "Left", "Right" })
            {
                Limb(s + "UpLeg", s + "Leg", 0.075f, 0.07f, m);
                Ball(s + "Leg", 0.058f, m);
                Limb(s + "Leg", s + "Foot", 0.058f, 0.052f, m);
                Limb(s + "Foot", s + "Toe_End", 0.05f, 0.04f, m, new Vector3(0f, 0.02f, -0.02f));
                Ball(s + "Arm", 0.062f, m);
                Limb(s + "Arm", s + "ForeArm", 0.05f, 0.05f, m);
                Ball(s + "ForeArm", 0.045f, m);
                Limb(s + "ForeArm", s + "Hand", 0.042f, 0.042f, m);
                Limb(s + "Hand", s + "HandEnd", 0.035f, 0.022f, m);
            }
            // корпус: таз, низ (узкий), верх (плечи шире — «перевёрнутый треугольник»), шея, голова
            Shape("Hips", PrimitiveType.Sphere, new Vector3(0f, -0.01f, 0f), new Vector3(0.30f, 0.16f, 0.20f), m);
            Shape("Spine", PrimitiveType.Capsule, new Vector3(0f, 0.04f, 0f), new Vector3(0.25f, 0.1f, 0.19f), m);
            Shape("Spine1", PrimitiveType.Capsule, new Vector3(0f, 0.1f, 0f), new Vector3(0.36f, 0.14f, 0.22f), m);
            Shape("Spine2", PrimitiveType.Capsule, new Vector3(0f, 0.05f, 0f), new Vector3(0.52f, 0.12f, 0.24f), m);
            Shape("Neck", PrimitiveType.Capsule, new Vector3(0f, 0.04f, 0f), new Vector3(0.09f, 0.05f, 0.09f), m);
            Shape("Head", PrimitiveType.Sphere, new Vector3(0f, 0.06f, 0.01f), new Vector3(0.19f, 0.24f, 0.21f), m);
        }

        private void Shape(string bone, PrimitiveType type, Vector3 local, Vector3 scale, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = bone + "-part";
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(bones[bone], false);
            go.transform.localPosition = local;
            go.transform.localScale = scale;
            Finish(go, m);
        }

        private void Ball(string bone, float r, Material m)
        {
            Shape(bone, PrimitiveType.Sphere, Vector3.zero, Vector3.one * (r * 2f), m);
        }

        /// <summary>сегмент от кости a до кости b: капсула по оси, ширина от wa к wb (берём среднюю)</summary>
        private void Limb(string a, string b, float wa, float wb, Material m, Vector3 offset = default)
        {
            Transform ta = bones[a], tb = bones[b];
            Vector3 d = tb.localPosition;
            float len = d.magnitude;
            if (len < 1e-4f) return;
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = a + "-part";
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(ta, false);
            go.transform.localPosition = d * 0.5f + offset;
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, d / len);
            float w = wa + wb;
            go.transform.localScale = new Vector3(w, len * 0.5f + w * 0.25f, w);
            Finish(go, m);
        }

        private static void Finish(GameObject go, Material m)
        {
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.On;
        }
    }
}

using UnityEngine;

namespace Athi
{
    /// <summary>
    /// A small playground that shows off every mechanic. Built at runtime when the scene has no AthiLevel,
    /// or baked into the scene with Athi > Create Test Level (then edit it freely).
    ///   • Coral wall (2.5 m): Space to grab (jump first if it is high), shimmy to the corner, W to pull up.
    ///   • Lavender wall (4.6 m): too high to jump. Push a yellow crate (E, W, E) against it, climb the crate, then the wall.
    ///   • Peach wall + blue tower: hang on the peach wall, look back and up at the tower, Space to launch over and grab it.
    ///   • Four hackable security cameras and a vending machine for the AI.
    ///   • Two guards: one watching the crates, one by the tower.
    /// </summary>
    public static class TestLevel
    {
        public static GameObject Build()
        {
            var root = new GameObject("Test Level");
            root.AddComponent<AthiLevel>();
            var t = root.transform;

            var cream = new Color(0.96f, 0.9f, 0.78f);
            var coral = new Color(1f, 0.56f, 0.46f);
            var lavender = new Color(0.72f, 0.66f, 0.96f);
            var sky = new Color(0.5f, 0.72f, 0.96f);
            var peach = new Color(1f, 0.74f, 0.55f);
            var crate = new Color(1f, 0.82f, 0.28f);
            var slate = new Color(0.35f, 0.38f, 0.45f);

            // ground
            var ground = Block(t, "Ground", new Vector3(0, -0.5f, 4), new Vector3(50, 1, 50), Color.white);
            ground.GetComponent<Renderer>().sharedMaterial =
                Palette.Checker(new Color(0.58f, 0.84f, 0.64f), new Color(0.52f, 0.78f, 0.59f), new Vector2(25, 25));

            // spawn
            var sp = new GameObject("SpawnPoint");
            sp.transform.SetParent(t, false);
            sp.transform.SetPositionAndRotation(new Vector3(0, 1f, -8), Quaternion.identity);
            sp.AddComponent<SpawnPoint>();

            // ---- shimmy wall with an inside corner ----
            Block(t, "Ledge Wall", new Vector3(-9, 1.25f, 0), new Vector3(8, 2.5f, 1.2f), coral);
            Block(t, "Ledge Wall Corner", new Vector3(-12.4f, 1.25f, 4.6f), new Vector3(1.2f, 2.5f, 8f), coral);

            // ---- high wall + pushable crates ----
            Block(t, "High Wall", new Vector3(3, 2.3f, 6), new Vector3(7, 4.6f, 1.2f), lavender);
            Block(t, "High Wall Deck", new Vector3(3, 4.4f, 7.6f), new Vector3(7, 0.4f, 2f), lavender);
            Crate(t, "Crate A", new Vector3(4.5f, 0.7f, -1.5f), 1.4f, crate);
            Crate(t, "Crate B", new Vector3(9f, 0.7f, 2f), 1.4f, crate);
            Crate(t, "Crate C (small)", new Vector3(-3f, 0.5f, -3.5f), 1.0f, crate);

            // ---- launch gap: peach wall (grab from the ground) faces the blue tower 5 m behind you ----
            Block(t, "Launch Wall", new Vector3(-3, 1.25f, 20.6f), new Vector3(6, 2.5f, 1.2f), peach);
            Block(t, "Tower", new Vector3(-3, 2.3f, 13f), new Vector3(6, 4.6f, 3f), sky);

            // ---- props ----
            Block(t, "Camera Pole", new Vector3(-15f, 2f, -6f), new Vector3(0.4f, 4f, 0.4f), slate);
            Block(t, "Bench", new Vector3(8f, 0.25f, -7f), new Vector3(3f, 0.5f, 1f), cream);
            Block(t, "Step", new Vector3(12f, 0.5f, 10f), new Vector3(2f, 1f, 2f), cream);
            Block(t, "Step 2", new Vector3(12f, 1.25f, 12.5f), new Vector3(2f, 2.5f, 2f), cream);

            // ---- hackable cameras (forward = out of the wall) ----
            Cam(t, "Camera Start", new Vector3(1f, 3.2f, 5.38f), Quaternion.LookRotation(Vector3.back));
            Cam(t, "Camera Tower", new Vector3(-6.02f, 3.4f, 13f), Quaternion.LookRotation(Vector3.left));
            Cam(t, "Camera Pole", new Vector3(-14.78f, 3.5f, -6f), Quaternion.LookRotation(Vector3.right));
            Cam(t, "Camera Launch", new Vector3(-1f, 2.1f, 21.22f), Quaternion.LookRotation(Vector3.forward));

            // ---- vending machine (cans come out of the glass side) ----
            var vm = new GameObject("Vending Machine");
            vm.transform.SetParent(t, false);
            vm.transform.localPosition = new Vector3(8f, 0f, -3.5f);
            vm.transform.localRotation = Quaternion.LookRotation(Vector3.left);
            var vmBody = Block(vm.transform, "Body", new Vector3(0, 1f, 0), new Vector3(1.1f, 2f, 0.8f), new Color(0.86f, 0.2f, 0.24f));
            vmBody.transform.localRotation = Quaternion.identity;
            var glass = Block(vm.transform, "Glass", new Vector3(-0.15f, 1.25f, 0.41f), new Vector3(0.65f, 1.1f, 0.04f), new Color(0.6f, 0.82f, 0.95f));
            Object.DestroyImmediate(glass.GetComponent<Collider>());
            Block(vm.transform, "Flap", new Vector3(-0.15f, 0.4f, 0.41f), new Vector3(0.6f, 0.2f, 0.04f), new Color(0.15f, 0.15f, 0.18f));
            vm.AddComponent<VendingMachine>();

            // ---- guards (blue axis = the way they look) ----
            GuardAt(t, "Guard Crates", new Vector3(10f, 0.97f, 5f), Quaternion.LookRotation(new Vector3(-1f, 0, -0.6f)));
            GuardAt(t, "Guard Tower", new Vector3(3f, 0.97f, 13f), Quaternion.LookRotation(Vector3.left));

            return root;
        }

        static void GuardAt(Transform parent, string name, Vector3 pos, Quaternion rot)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pos, rot);
            go.AddComponent<Guard>();
        }

        static GameObject Block(Transform parent, string name, Vector3 pos, Vector3 size, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = Palette.Toon(color);
            return go;
        }

        static void Crate(Transform parent, string name, Vector3 pos, float size, Color color)
        {
            var go = Block(parent, name, pos, Vector3.one * size, color);
            go.AddComponent<Pushable>();
        }

        static void Cam(Transform parent, string name, Vector3 pos, Quaternion rot)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pos, rot);
            go.transform.localScale = Vector3.one * 1.6f;
            go.AddComponent<HackableCamera>();
        }
    }
}

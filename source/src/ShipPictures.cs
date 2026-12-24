using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The game's ships, one after the other, where the picture of the target would be for crew who have BOTE. The game
    /// has no picture of a ship, only its map icon,
    /// so the pictures were taken in its encyclopedia and come with the mod. A ship without one, such as another mod's,
    /// isn't shown.
    /// </summary>
    internal sealed class ShipPictures : MonoBehaviour
    {
        private const float Each = 5f;

        private ShipDefinition[] ships = new ShipDefinition[0];
        private Image picture = null!;
        private TextMeshProUGUI title = null!;
        private int at;
        private float next;

        /// <param name="over">The target picture on the cockpit screen.</param>
        /// <param name="font">Any text on that screen.</param>
        public static ShipPictures? Put(Transform over, TMP_FontAsset? font)
        {
            ShipDefinition[] all = Encyclopedia.i.ships.Where(s => s != null && PictureOf(s.unitName) != null).ToArray();
            if (all.Length == 0)
                return null;
            Image back = Add<Image>("NOMultiCrewTogether ships", over, Vector2.zero, Vector2.one);
            back.color = Color.black;
            ShipPictures made = back.gameObject.AddComponent<ShipPictures>();
            made.ships = all;
            made.at = Random.Range(0, all.Length);
            made.picture = Add<Image>("ship", back.transform, new Vector2(0.1f, 0.25f), new Vector2(0.9f, 0.95f));
            made.picture.preserveAspect = true;
            made.title = Add<TextMeshProUGUI>("name", back.transform, new Vector2(0.05f, 0.03f), new Vector2(0.95f, 0.22f));
            if (font != null)
                made.title.font = font;
            made.title.alignment = TextAlignmentOptions.Center;
            made.title.enableAutoSizing = true;
            made.title.fontSizeMin = 1f;
            made.Show();
            return made;
        }

        private static readonly Dictionary<string, Sprite?> pictures = new Dictionary<string, Sprite?>();

        private static Sprite? PictureOf(string ship)
        {
            if (pictures.TryGetValue(ship, out Sprite? known))
                return known;
            Sprite? made = null;
            using (Stream? file = typeof(ShipPictures).Assembly.GetManifestResourceStream("ship:" + ship))
                if (file != null)
                {
                    var bytes = new byte[file.Length];
                    file.Read(bytes, 0, bytes.Length);
                    var image = new Texture2D(2, 2);
                    if (image.LoadImage(bytes))
                        made = Sprite.Create(image, new Rect(0f, 0f, image.width, image.height), new Vector2(0.5f, 0.5f));
                }
            return pictures[ship] = made;
        }

        private static T Add<T>(string name, Transform under, Vector2 from, Vector2 to) where T : Graphic
        {
            var made = new GameObject(name, typeof(RectTransform)) { layer = under.gameObject.layer };
            var place = (RectTransform)made.transform;
            place.SetParent(under, false);
            place.anchorMin = from;
            place.anchorMax = to;
            place.offsetMin = place.offsetMax = Vector2.zero;
            T graphic = made.AddComponent<T>();
            graphic.raycastTarget = false;
            return graphic;
        }

        private void Update()
        {
            if (Time.unscaledTime < next)
                return;
            at = (at + 1) % ships.Length;
            Show();
        }

        private void Show()
        {
            next = Time.unscaledTime + Each;
            picture.sprite = PictureOf(ships[at].unitName);
            title.text = ships[at].unitName;
        }
    }
}

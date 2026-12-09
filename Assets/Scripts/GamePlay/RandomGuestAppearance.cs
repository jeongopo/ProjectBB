using System;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;

namespace GamePlay
{
    internal sealed class RandomGuestAppearance : MonoBehaviour
    {
        private const int DirectionCount = 4;
        private const int BodyFramesPerDirection = 6;
        private const int WalkFrameCount = 4;
        private const int SeatedFrame = 5;
        private const float WalkFramesPerSecond = 8f;
        private const float BlinkDuration = 0.12f;
        private const float StandingHeadOffset = 10f / 16f;
        private const float SeatedHeadOffset = 7f / 16f;
        private const string ResourceRoot = "Art/Guests/";

        private static Sprite[] _bodies;
        private static Sprite[] _openFaces;
        private static Sprite[] _blinkFaces;
        private static Sprite[] _headwear;

        private SpriteRenderer _body;
        private SpriteRenderer _face;
        private SpriteRenderer _hair;
        private int _faceVariant;
        private int _hairVariant;
        private int _direction;
        private int _bodyFrame = -1;
        private float _walkTime;
        private float _nextBlink;
        private float _blinkUntil;

        internal static RandomGuestAppearance Create(SpriteRenderer body)
        {
            _bodies ??= LoadFrames("GuestBodies");
            _openFaces ??= LoadFrames("GuestHeads_Open");
            _blinkFaces ??= LoadFrames("GuestHeads_Blink");
            _headwear ??= LoadFrames("GuestHeadwear");
            if (body == null || _bodies.Length != DirectionCount * BodyFramesPerDirection ||
                _openFaces.Length == 0 || _openFaces.Length % DirectionCount != 0 ||
                _openFaces.Length != _blinkFaces.Length || _headwear.Length == 0 || _headwear.Length % DirectionCount != 0)
            {
                Debug.LogWarning("랜덤 손님 스프라이트 시트의 프레임 수가 맞지 않습니다.", body);
                return null;
            }

            RandomGuestAppearance appearance = body.gameObject.AddComponent<RandomGuestAppearance>();
            appearance.Initialize(body);
            return appearance;
        }

        private static Sprite[] LoadFrames(string name)
        {
            Sprite[] frames = Resources.LoadAll<Sprite>(ResourceRoot + name);
            Array.Sort(frames, (first, second) => string.CompareOrdinal(first.name, second.name));
            return frames;
        }

        private void Initialize(SpriteRenderer body)
        {
            _body = body;
            _faceVariant = Random.Range(0, _openFaces.Length / DirectionCount);
            _hairVariant = Random.Range(0, _headwear.Length / DirectionCount);
            _nextBlink = Time.time + Random.Range(2f, 5f);

            SortingGroup group = body.gameObject.AddComponent<SortingGroup>();
            group.sortingLayerID = body.sortingLayerID;
            group.sortingOrder = body.sortingOrder;
            _body.sortingOrder = 0;
            _body.color = Color.white;
            _face = CreateLayer("GuestFace", 1);
            _hair = CreateLayer("GuestHeadwear", 2);
            Tick(Vector2.zero, false);
        }

        private SpriteRenderer CreateLayer(string objectName, int order)
        {
            GameObject layer = new GameObject(objectName);
            layer.layer = gameObject.layer;
            layer.transform.SetParent(transform, false);
            SpriteRenderer renderer = layer.AddComponent<SpriteRenderer>();
            renderer.sharedMaterial = _body.sharedMaterial;
            renderer.sortingLayerID = _body.sortingLayerID;
            renderer.sortingOrder = order;
            renderer.maskInteraction = _body.maskInteraction;
            return renderer;
        }

        internal void Tick(Vector2 displacement, bool seated)
        {
            bool walking = !seated && displacement.sqrMagnitude > 0.00000001f;
            int pose = seated ? SeatedFrame : 0;
            if (walking)
            {
                _direction = Mathf.Abs(displacement.x) > Mathf.Abs(displacement.y)
                    ? (displacement.x < 0f ? 1 : 3)
                    : (displacement.y < 0f ? 0 : 2);
                _walkTime = Mathf.Repeat(_walkTime + Time.deltaTime, WalkFrameCount / WalkFramesPerSecond);
                pose = 1 + Mathf.FloorToInt(_walkTime * WalkFramesPerSecond);
            }
            else
            {
                _walkTime = 0f;
            }

            int bodyFrame = _direction * BodyFramesPerDirection + pose;
            if (bodyFrame != _bodyFrame)
            {
                _bodyFrame = bodyFrame;
                _body.sprite = _bodies[bodyFrame];
                _hair.sprite = _headwear[_hairVariant * DirectionCount + _direction];
                Vector3 headPosition = Vector3.up * (seated ? SeatedHeadOffset : StandingHeadOffset);
                _face.transform.localPosition = headPosition;
                _hair.transform.localPosition = headPosition;
            }

            float now = Time.time;
            if (now >= _nextBlink)
            {
                _blinkUntil = now + BlinkDuration;
                _nextBlink = now + Random.Range(2.5f, 5.5f);
            }

            int faceFrame = _faceVariant * DirectionCount + _direction;
            Sprite face = now < _blinkUntil && _direction != 2 ? _blinkFaces[faceFrame] : _openFaces[faceFrame];
            if (_face.sprite != face)
            {
                _face.sprite = face;
            }
        }
    }
}

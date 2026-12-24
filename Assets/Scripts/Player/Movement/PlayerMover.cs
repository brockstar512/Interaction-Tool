using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace IT.Player.Movement
{
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(BoxCollider2D))]
    public class PlayerMover : MonoBehaviour
    {
        //put this in abstract class?

        const float WALK_SPEED = 5f;
        const float SLOW_SPEED = 2f;
        Rigidbody2D _rb;


        void Start()
        {
            _rb = GetComponent<Rigidbody2D>();
        }

        public void Move(Vector2 movement)
        {
            // Epic 6 Story 6.5 (OQ-13): the one shared group check.
            Vector2 step = IT.CameraSystem.GroupRules.AdjustStep(this, movement * GetSpeed() * Time.deltaTime);
            _rb.MovePosition(_rb.position + step);
        }

        float GetSpeed()
        {
            return WALK_SPEED;
        }


    }
}

using UnityEngine;

namespace PGIM.Sekiro2D
{
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(Animator))]
    [RequireComponent(typeof(SpriteRenderer))]
    public class PlayerController : MonoBehaviour
    {
        [Header("Movement Settings")]
        [SerializeField] private float moveSpeed = 8f;
        [SerializeField] private float jumpForce = 12f;
        [SerializeField] private float acceleration = 50f;
        [SerializeField] private float deceleration = 50f;

        [Header("Air & Jump Tuning")]
        [SerializeField, Range(0.1f, 1f)] private float airSpeedMultiplier = 0.55f; // Kecepatan maju di udara jadi 55% (~4.4f)
        [SerializeField] private float fallMultiplier = 2.2f; // Mempercepat jatuh agar lompatan lebih padat

        [Header("Ground Check")]
        [SerializeField] private Transform groundCheck;
        [SerializeField] private float groundCheckRadius = 0.15f;
        [SerializeField] private LayerMask groundLayer;

        [Header("Combat Reference")]
        [SerializeField] private PlayerCombat playerCombat;

        [Header("Ladder Settings")]
        // Kecepatan panjat vertikal (unit/detik) saat naik / turun tangga.
        [SerializeField] private float climbSpeed = 4.5f;
        // Kecepatan menggeser pemain ke tengah batang tangga (unit/detik).
        [SerializeField] private float ladderAlignSpeed = 12f;

        // Tag untuk collider trigger tangga. Harus terdaftar di
        // ProjectSettings > TagManager (lihat Tools/Setup Climb Animation).
        private const string LadderTag = "Ladder";
        // Nama parameter bool pada Animator untuk state "Climb".
        private const string AnimParamIsClimbing = "IsClimbing";
        // Nama state "Climb" di Animator Controller Player.
        private const string AnimStateClimb = "Climb";

        // Components
        private Rigidbody2D rb;
        private Animator anim;
        private SpriteRenderer spriteRenderer;
        private Collider2D playerCollider;

        // Input & State
        private float horizontalInput;
        private float verticalInput;
        private bool isGrounded;
        private bool isFacingRight = true;

        private readonly System.Collections.Generic.List<Collider2D> ignoredPlatforms = new System.Collections.Generic.List<Collider2D>();

        // --- State memanjat tangga ---
        // Transform tangga yang sedang disentuh (collider trigger ber-tag "Ladder").
        private Transform currentLadder;
        // gravityScale asli Rigidbody2D, dikembalikan saat selesai memanjat.
        private float defaultGravityScale = 1f;
        // True kalau Animator punya parameter bool "IsClimbing".
        private bool hasIsClimbingParam;

        // External control flags
        public bool IsAttacking => playerCombat != null && playerCombat.IsAttacking;
        public bool IsParrying => playerCombat != null && playerCombat.IsParrying;
        public bool IsGrounded => isGrounded;
        public bool IsDashing { get; private set; }
        public bool IsInvulnerable { get; private set; }
        // True ketika pemain sudah mati -> seluruh input & pergerakan dihentikan.
        public bool IsDead => playerCombat != null && playerCombat.IsDead;
        // True ketika pemain sedang stagger (Guard Break) -> tidak bisa bergerak/bertarung.
        public bool IsStaggered => playerCombat != null && playerCombat.IsStaggered;
        // True ketika pemain sedang menahan tombol defend (hold-block).
        // Dipakai PlayerCombat & PlayerController agar animasi "Defend" tidak ditimpa
        // oleh animasi gerakan (Idle / Run).
        public bool IsBlocking => playerCombat != null && playerCombat.IsBlocking;
        // True ketika pemain sedang mengeksekusi Deathblow (eksekusi musuh).
        public bool IsDeathblowing => playerCombat != null && playerCombat.IsDeathblowing;
        // True ketika pemain sedang memanjat tangga vertikal.
        // Dipakai PlayerCombat agar aksi serang / parry tidak bisa dipicu
        // di tengah tangga (animasi combat akan menimpa animasi panjat).
        public bool IsClimbing { get; private set; }

        [Header("Dodge Settings")]
        [SerializeField] private float dashSpeed = 14f;
        [SerializeField] private float dashDuration = 0.3f;
        [SerializeField] private float dashCooldown = 0.6f;
        private float lastDashTime = -999f;

        private void Awake()
        {
            rb = GetComponent<Rigidbody2D>();
            anim = GetComponent<Animator>();
            spriteRenderer = GetComponent<SpriteRenderer>();

            // Collider tubuh pemain. Dipakai untuk MENONAKTIFKAN collision dengan
            // platform satu arah (PlatformEffector2D) saat memanjat tangga, lalu
            // diaktifkan kembali begitu selesai memanjat.
            playerCollider = GetComponent<Collider2D>();
            if (playerCollider == null)
            {
                // Kalau collider tubuh ada di child, cari yang BUKAN trigger
                // (IgnoreCollision harus diarahkan ke collider body).
                Collider2D[] children = GetComponentsInChildren<Collider2D>();
                foreach (Collider2D child in children)
                {
                    if (child != null && !child.isTrigger)
                    {
                        playerCollider = child;
                        break;
                    }
                }
            }

            // Simpan gravityScale asli supaya bisa dikembalikan saat selesai memanjat.
            defaultGravityScale = rb.gravityScale;

            // Cek sekali di Awake apakah Animator punya parameter bool "IsClimbing".
            // Kalau controller-nya belum punya parameter itu, pemanggilan
            // SetBool akan menghasilkan error setiap frame, jadi di sini dicek
            // lebih dulu dan hanya di-set bila parameternya benar-benar ada.
            hasIsClimbingParam = HasAnimatorBoolParameter(AnimParamIsClimbing);

            if (playerCombat == null)
            {
                playerCombat = GetComponent<PlayerCombat>();
            }

            if (groundCheck == null)
            {
                Transform found = transform.Find("GroundCheck");
                if (found != null)
                {
                    groundCheck = found;
                }
                else
                {
                    Debug.LogWarning("[PlayerController] GroundCheck transform not assigned and not found on child objects!");
                }
            }
        }

        private void Update()
        {
            // Pemain yang sudah mati tidak boleh menerima input lagi (A/D, lompat, dodge, dll).
            if (IsDead)
            {
                StopHorizontalMovement();
                UpdateAnimator();
                return;
            }

            // Read horizontal input (A/D or Left/Right Arrow)
            horizontalInput = Input.GetAxisRaw("Horizontal");

            // Read vertical input (W/S or Up/Down Arrow) - dipakai untuk memanjat tangga.
            verticalInput = Input.GetAxisRaw("Vertical");

            // Ground check using Physics2D.OverlapCircle
            if (groundCheck != null)
            {
                isGrounded = Physics2D.OverlapCircle(groundCheck.position, groundCheckRadius, groundLayer);
            }

            // Jump input (Space)
            if (Input.GetButtonDown("Jump"))
            {
                if (IsClimbing)
                {
                    // Lompat lepas dari tangga: batalkan status memanjat lalu beri
                    // dorongan lompat supaya pemain melepaskan diri dari batang.
                    StopClimbing();
                    JumpOffLadder();
                }
                else if (isGrounded && !IsAttacking && !IsParrying && !IsDashing && !IsStaggered)
                {
                    Jump();
                }
            }

            // Mulai memanjat: menyentuh trigger "Ladder" + menekan arah atas/bawah,
            // selama tidak sedang attacking / parrying / blocking / dashing /
            // staggered / dead.
            if (!IsClimbing && currentLadder != null && Mathf.Abs(verticalInput) > 0.1f && CanStartClimbing())
            {
                StartClimbing();
            }

            // Dodge input (LeftShift or L)
            bool isStunned = playerCombat != null && (playerCombat.IsHurt || playerCombat.IsDead || playerCombat.IsStaggered);
            if (!IsClimbing
                && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.L))
                && isGrounded
                && !IsDashing
                && Time.time >= lastDashTime + dashCooldown
                && !isStunned
                && !IsDeathblowing)
            {
                StartDodge();
            }

            // Handle facing direction flip
            // Tidak boleh berbalik arah saat sedang menyerang / parry / block (hold-defend)
            // supaya pose / animasi yang sedang aktif tidak terganggu.
            // Saat memanjat tangga, arah hadap juga dikunci (pemain menghadap batang).
            if (!IsClimbing && !IsAttacking && !IsParrying && !IsBlocking && !IsDashing && !IsStaggered)
            {
                if (horizontalInput > 0f && !isFacingRight)
                {
                    Flip();
                }
                else if (horizontalInput < 0f && isFacingRight)
                {
                    Flip();
                }
            }

            // Update Animator parameters
            UpdateAnimator();
        }

        private void FixedUpdate()
        {
            // Pemain yang sudah mati tidak boleh bergerak lagi (tidak bisa digeser dengan A/D).
            if (IsDead)
            {
                StopHorizontalMovement();
                return;
            }

            // Saat memanjat, gerak diatur sepenuhnya oleh UpdateClimbMovement():
            // gravitasi dimatikan, gerak vertikal manual, dan X disejajarkan
            // ke batang tangga (bukan lewat Move() biasa).
            if (IsClimbing)
            {
                UpdateClimbMovement();
                return;
            }

            if (!IsDashing)
            {
                Move();
            }
        }

        // ==================================================================
        // PANJAT TANGGA VERTIKAL
        // ==================================================================

        /// <summary>
        /// Syarat pemain boleh mulai memanjat tangga.
        ///
        /// Semua aksi combat (serang / parry / block / dash) dikunci supaya
        /// animasi combat tidak menimpa animasi panjat di tengah tangga.
        /// </summary>
        private bool CanStartClimbing()
{
    if (IsDead || IsAttacking || IsParrying || IsBlocking || IsDashing || IsStaggered) return false;
    if (IsDeathblowing) return false;
    if (playerCombat != null && playerCombat.IsHurt) return false;
    return true;
}

        private void StartClimbing()
        {
            if (IsClimbing || currentLadder == null) return;

            // Memulai memanjat dari atas = berdiri di pijakan platform satu arah
            // lalu menekan arah bawah. Kalau yang di bawah kaki adalah lantai dasar
            // (solid), turun memanjat tidak mungkin terjadi: UpdateClimbMovement()
            // akan langsung mendeteksi lantai dasar dan memanggil StopClimbing()
            // lagi -> kedip (flicker) Start/Stop yang tidak pernah berhenti.
            // Karena itu starting dari atas hanya boleh kalau pijakannya PLATFORM
            // SATU ARAH (PlatformEffector2D) yang bisa dilepas.
            if (verticalInput < -0.1f && isGrounded && !CanStartClimbFromTop())
            {
                return;
            }

            IsClimbing = true;
            rb.gravityScale = 0f;
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, 0f);

            // Nonaktifkan collision dengan platform satu arah (PlatformEffector2D)
            // yang dilewati tangga, supaya pemain bisa naik/turun menembus pijakan.
            IgnoreOneWayPlatforms();

            // Jika mulai memanjat dari posisi berdiri di atas (tekan S/Bawah),
            // turunkan posisi Y sedikit (0.08 unit) agar langsung lepas dari pijakan lantai atas
            if (verticalInput < -0.1f && isGrounded)
            {
                rb.position = new Vector2(rb.position.x, rb.position.y - 0.08f);
                isGrounded = false;
            }

            anim.speed = 1f;
            SetAnimatorClimbing(true);
        }

        public void StopClimbing()
        {
            if (!IsClimbing) return;

            IsClimbing = false;

            // Kembalikan gravitasi & nolkan sisa kecepatan vertikal agar tidak "loncat dikit" di ujung atas
            rb.gravityScale = defaultGravityScale;
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, 0f);

            // Aktifkan kembali collision dengan platform satu arah yang tadi di-ignore
            RestoreIgnoredPlatforms();

            anim.speed = 1f;
            SetAnimatorClimbing(false);
        }

        /// <summary>
        /// Mengumpulkan semua collider bertipe PlatformEffector2D yang overlap
        /// dengan area tangga, lalu MENONAKTIFKAN collision pemain terhadap
        /// collider tersebut supaya pemain bisa melewati pijakan satu arah
        /// saat memanjat.
        /// </summary>
        private void IgnoreOneWayPlatforms()
        {
            ignoredPlatforms.Clear();

            if (playerCollider == null || currentLadder == null) return;

            Collider2D ladderCol = currentLadder.GetComponent<Collider2D>();
            if (ladderCol == null) return;

            // Cari semua collider platform satu arah (PlatformEffector2D) yang bersentuhan
            // dengan area tangga. Layer mask dipakai -1 (semua layer) supaya platform
            // yang berada di layer lain (mis. Ground / OneWay) ikut terdeteksi.
            Collider2D[] overlapping = Physics2D.OverlapBoxAll(ladderCol.bounds.center, ladderCol.bounds.size, -1);
            foreach (Collider2D col in overlapping)
            {
                if (col != null && col != playerCollider && col.GetComponent<PlatformEffector2D>() != null)
                {
                    Physics2D.IgnoreCollision(playerCollider, col, true);
                    ignoredPlatforms.Add(col);
                }
            }
        }

        /// <summary>
        /// Mengaktifkan kembali collision pemain terhadap platform satu arah
        /// yang tadi di-ignore saat memanjat.
        /// </summary>
        private void RestoreIgnoredPlatforms()
        {
            if (playerCollider == null)
            {
                ignoredPlatforms.Clear();
                return;
            }

            foreach (Collider2D col in ignoredPlatforms)
            {
                if (col != null)
                {
                    Physics2D.IgnoreCollision(playerCollider, col, false);
                }
            }
            ignoredPlatforms.Clear();
        }

        /// <summary>
        /// Mengecek apakah pijakan tempat pemain berdiri (saat mau mulai memanjat
        /// dari atas) adalah platform satu arah (PlatformEffector2D).
        ///
        /// Kalau pijkannya platform satu arah, pemain bisa melepaskannya dan
        /// turun memanjat. Kalau pijkannya lantai dasar (solid), turun memanjat
        /// dari atas tidak mungkin terjadi.
        /// </summary>
        private bool CanStartClimbFromTop()
        {
            if (groundCheck == null) return true;

            Collider2D[] groundHits = Physics2D.OverlapCircleAll(groundCheck.position, groundCheckRadius, groundLayer);
            foreach (Collider2D hit in groundHits)
            {
                if (hit == null || hit == playerCollider) continue;
                if (hit.isTrigger) continue;

                // Ada pijakan solid di bawah -> tidak bisa mulai memanjat dari atas.
                if (hit.GetComponent<PlatformEffector2D>() == null) return false;
            }

            return true;
        }

        private void JumpOffLadder()
        {
            float awayDir = isFacingRight ? 1f : -1f;
            rb.linearVelocity = new Vector2(awayDir * 2f, jumpForce);
            anim.SetTrigger("Jump");
        }

        private void UpdateClimbMovement()
        {
            if (currentLadder == null)
            {
                StopClimbing();
                return;
            }

            // Cek apakah kaki menyentuh tanah padat yang BUKAN platform tembus (lantai dasar)
            if (verticalInput < -0.1f && groundCheck != null)
            {
                Collider2D[] groundHits = Physics2D.OverlapCircleAll(groundCheck.position, groundCheckRadius, groundLayer);
                foreach (Collider2D hit in groundHits)
                {
                    if (hit == null) continue;

                    // Abaikan trigger (mis. trigger tangga) dan collider tubuh pemain sendiri.
                    if (hit.isTrigger || hit == playerCollider) continue;

                    // Kalau collider ini BUKAN salah satu platform satu arah yang
                    // sedang di-ignore, berarti ini lantai dasar -> berhenti memanjat
                    // dan kembali ke state normal (Idle / Run).
                    if (!ignoredPlatforms.Contains(hit))
                    {
                        StopClimbing();
                        return;
                    }
                }
            }

            // Sejajarkan X pemain ke tengah batang tangga
            float targetX = currentLadder.position.x;
            float currentX = rb.position.x;
            float newX = Mathf.MoveTowards(currentX, targetX, ladderAlignSpeed * Time.fixedDeltaTime);

            if (!Mathf.Approximately(newX, currentX))
            {
                Vector2 pos = rb.position;
                pos.x = newX;
                rb.position = pos;
            }

            rb.linearVelocity = new Vector2(0f, verticalInput * climbSpeed);
        }

        /// <summary>
        /// Memasang / melepas parameter bool "IsClimbing" pada Animator.
        /// </summary>
        private void SetAnimatorClimbing(bool value)
        {
            // Hanya set bila parameternya memang ada di controller, kalau tidak
            // Unity akan spam error "parameter not found" setiap frame.
            if (!hasIsClimbingParam) return;
            anim.SetBool(AnimParamIsClimbing, value);
        }

        /// <summary>
        /// Mengecek apakah Animator punya parameter bool dengan nama tertentu.
        /// Dicek sekali di Awake supaya pemanggilan SetBool tidak error.
        /// </summary>
        private bool HasAnimatorBoolParameter(string parameterName)
        {
            if (anim == null) return false;

            foreach (AnimatorControllerParameter parameter in anim.parameters)
            {
                if (parameter.name == parameterName && parameter.type == AnimatorControllerParameterType.Bool)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Deteksi masuk ke trigger tangga (collider ber-tag "Ladder").
        /// </summary>
        private void OnTriggerEnter2D(Collider2D other)
        {
            if (other == null) return;
            if (!other.CompareTag(LadderTag)) return;

            // Simpan referensi transform tangga yang sedang disentuh.
            currentLadder = other.transform;
        }

        /// <summary>
        /// Deteksi keluar dari trigger tangga (collider ber-tag "Ladder").
        /// Saat keluar, memanjat otomatis dihentikan dan gravitasi dikembalikan.
        /// </summary>
        private void OnTriggerExit2D(Collider2D other)
        {
            if (other == null) return;
            if (!other.CompareTag(LadderTag)) return;

            // Keluar dari trigger tangga yang sedang dipakai.
            if (currentLadder != null && currentLadder != other.transform) return;

            currentLadder = null;
            StopClimbing();
        }

        /// <summary>
        /// Menghentikan pergerakan horizontal (kecepatan vertikal tetap dibiarkan agar gravitasi bekerja).
        /// </summary>
        private void StopHorizontalMovement()
        {
            if (rb == null) return;
            if (Mathf.Approximately(rb.linearVelocity.x, 0f)) return;
            rb.linearVelocity = new Vector2(0f, rb.linearVelocity.y);
        }

       private void Move()
        {
            // Lock horizontal movement if attacking, parrying, blocking (hold-defend),
            // dashing, or staggered (Guard Break).
            bool isMovementLocked = IsAttacking || IsParrying || IsBlocking || IsDashing || IsStaggered || IsDead;

            // Batasi kecepatan maksimal saat berada di udara (!isGrounded)
            float currentMoveSpeed = isGrounded ? moveSpeed : moveSpeed * airSpeedMultiplier;

            float targetSpeed = isMovementLocked ? 0f : horizontalInput * currentMoveSpeed;
            float speedRate = Mathf.Abs(targetSpeed) > 0.01f ? acceleration : deceleration;
            float newVelocityX = Mathf.MoveTowards(rb.linearVelocity.x, targetSpeed, speedRate * Time.fixedDeltaTime);

            rb.linearVelocity = new Vector2(newVelocityX, rb.linearVelocity.y);

            // Percepat tarikan ke bawah saat mulai turun agar jarak lompat lebih padat
            if (!isGrounded && !IsDashing && rb.linearVelocity.y < 0f)
            {
                rb.linearVelocity += Vector2.up * Physics2D.gravity.y * (fallMultiplier - 1f) * Time.fixedDeltaTime;
            }
        }

        private void StartDodge()
        {
            lastDashTime = Time.time;
            StartCoroutine(DodgeRoutineCo());
        }

        private System.Collections.IEnumerator DodgeRoutineCo()
        {
            IsDashing = true;
            IsInvulnerable = true;
            anim.SetTrigger("Dodge");

            // Always perform Backstep opposite to current facing direction, ignoring horizontal input
            float dashDir = isFacingRight ? -1f : 1f;

            float elapsed = 0f;
            while (elapsed < dashDuration)
            {
                rb.linearVelocity = new Vector2(dashDir * dashSpeed, 0f);
                elapsed += Time.fixedDeltaTime;
                yield return new WaitForFixedUpdate();
            }

            rb.linearVelocity = new Vector2(0f, rb.linearVelocity.y);
            IsDashing = false;
            IsInvulnerable = false;
        }

        private void Jump()
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, jumpForce);
            anim.SetTrigger("Jump");
        }

        private void Flip()
        {
            isFacingRight = !isFacingRight;
            Vector3 localScale = transform.localScale;
            localScale.x *= -1f;
            transform.localScale = localScale;
        }

        /// <summary>
        /// Menghadap pemain ke arah horizontal tertentu (dipakai saat Deathblow
        /// supaya pemain menghadap musuh yang akan dieksekusi).
        ///
        /// Scale visual (localScale.x) DAN flag isFacingRight diset langsung ke
        /// nilai yang sama, mengikuti pola Flip() milik EnemyKlewang, supaya
        /// keduanya tidak pernah berbeda.
        /// </summary>
        /// <param name="directionX">Arah horizontal tujuan (positif = kanan).</param>
        public void FaceTowards(float directionX)
        {
            // Nilai 0 (atau mendekati 0) -> tidak ada arah, jangan dibalik.
            if (Mathf.Abs(directionX) < 0.0001f) return;

            bool shouldFaceRight = directionX > 0f;
            if (shouldFaceRight == isFacingRight) return;

            isFacingRight = shouldFaceRight;

            Vector3 scale = transform.localScale;
            scale.x = Mathf.Abs(scale.x) * (isFacingRight ? 1f : -1f);
            transform.localScale = scale;
        }

        private void UpdateAnimator()
        {
            // ============================================================
            // MODE PANJAT TANGGA
            // ============================================================
            // Saat memanjat, parameter animasi lain (Speed / IsGrounded /
            // yVelocity) sengaja TIDAK dikirim supaya tidak menimpa state
            // animasi panjat (Idle / Run) di tengah tangga.
            //
            // Kalau pemain diam di tengah tangga (tidak menekan atas/bawah),
            // animasi panjat dijeda (anim.speed = 0f). Begitu pemain bergerak
            // naik/turun atau keluar dari tangga, anim.speed dikembalikan 1f.
            if (IsClimbing)
            {
                SetAnimatorClimbing(true);

                // Animasi panjat dijeda (anim.speed = 0f) HANYA kalau:
                //   1. pemain diam di tengah tangga (tidak menekan atas/bawah), dan
                //   2. Animator sudah benar-benar berada di state "Climb".
                //
                // Poin 2 penting: ketika anim.speed = 0f, state machine Animator
                // ikut berhenti, sehingga transisi masuk ke state "Climb" tidak
                // akan pernah selesai kalau langsung dijeda. Karena itu jeda
                // baru aktif setelah transisi selesai (IsName mengembalikan true
                // untuk state tujuan).
                bool isClimbIdle = Mathf.Abs(verticalInput) <= 0.1f;
                bool isInClimbState = anim.GetCurrentAnimatorStateInfo(0).IsName(AnimStateClimb);
                anim.speed = (isClimbIdle && isInClimbState) ? 0f : 1f;
                return;
            }

            // Pastikan animasi tidak tertinggal dijeda saat keluar dari tangga.
            if (anim.speed != 1f)
            {
                anim.speed = 1f;
            }

            // Ketika pemain menahan tombol defend (hold-block), kecepatan horizontal
            // di-report sebagai 0 supaya transisi "Idle -> Run" (Speed > 0.1) TIDAK
            // terpicu dan menimpa animasi "Defend".
            //
            // Catatan: state "Defend" di controller Player tidak punya transisi ke
            // "Run", jadi begitu pemain sudah masuk ke "Defend" dia akan MENAHAN
            // di sana selama tombol ditekan. Yang perlu dijaga di sini adalah
            // jangan sampai transisi "Idle -> Run" terjadi lebih dulu.
            float currentSpeed = Mathf.Abs(rb.linearVelocity.x);
            if (IsBlocking || IsParrying)
            {
                currentSpeed = 0f;
            }

            anim.SetFloat("Speed", currentSpeed);
            anim.SetBool("IsGrounded", isGrounded);
            anim.SetFloat("yVelocity", rb.linearVelocity.y);
        }

        private void OnDrawGizmosSelected()
        {
            if (groundCheck != null)
            {
                Gizmos.color = Color.green;
                Gizmos.DrawWireSphere(groundCheck.position, groundCheckRadius);
            }
        }
    }
}

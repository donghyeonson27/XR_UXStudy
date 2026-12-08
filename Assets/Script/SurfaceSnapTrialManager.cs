using System.Collections;
using System.IO;
using Oculus.Interaction;
using Oculus.Interaction.Grab;
using Oculus.Interaction.HandGrab;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

public enum PlacementCondition { Free, Snap }

public class SurfaceSnapTrialManager : MonoBehaviour
{
    //참가자 설정
    [SerializeField] private int participantNumber = 1; //기록용 참가자 번호
    [SerializeField] private int trialsPerBlock = 3; //블록당 과제 횟수 (4블록 × 3회 = 조건당 6회)
    [SerializeField] private float restTime = 1.5f; //과제 사이 쉬는 시간

    //연결할 오브젝트
    [SerializeField] private Transform station; //GrabStation (테이블, 시작·목표 표시, 안내문)
    [SerializeField] private Collider tableCollider; //전시 테이블의 콜라이더 (스냅할 표면)
    [SerializeField] private Transform artwork; //옮길 작품 오브제
    [SerializeField] private Renderer artworkRenderer; //오브제 색
    [SerializeField] private HandGrabInteractable grabInteractable; //오브제의 Hand Grab
    [SerializeField] private Transform startPoint; //시작 위치
    [SerializeField] private Transform targetPoint; //목표 위치
    [SerializeField] private Renderer targetRenderer; //목표 표시 색
    [SerializeField] private TMP_Text prompt; //지시문
    [SerializeField] private Transform head; //CenterEyeAnchor

    //테이블 위치
    [SerializeField] private float stationDistance = 0.45f; //머리 앞 거리
    [SerializeField] private float stationDrop = 0.5f; //눈높이보다 낮추는 값 (테이블 높이)

    //표면 스냅
    [SerializeField] private float snapRange = 0.1f; //표면에서 이 거리 안에서 놓으면 붙음

    //성공 판정
    [SerializeField] private float targetRadius = 0.04f; //목표 표시 반지름 (4cm)
    [SerializeField] private float targetHeight = 0.08f; //표시 위 8cm 안에서 놓으면 성공

    //오브제 색 (두 조건 모두 같은 피드백)
    [SerializeField] private Color normalColor = new Color(1f, 0.55f, 0.2f); //기본
    [SerializeField] private Color hoverColor = new Color(1f, 0.8f, 0.4f); //손이 가까이 왔을 때
    [SerializeField] private Color selectColor = new Color(0.4f, 0.8f, 1f); //잡았을 때

    //블록 순서 (ABBA : 스냅 없음 → 스냅 → 스냅 → 스냅 없음)
    private PlacementCondition[] order = { PlacementCondition.Free, PlacementCondition.Snap, PlacementCondition.Snap, PlacementCondition.Free };

    //진행 상태
    private int block = -1; //몇 번째 블록인지 (-1 : 시작 전, 0 ~ 3)
    private bool blockRunning; //블록 진행 중인지
    private bool measuring; //과제 측정 중인지
    private PlacementCondition condition; //지금 배치 방식

    //과제 기록
    private int trial; //블록 안에서 몇 번째 과제인지
    private int regrabs; //목표 밖에 놓고 다시 잡은 횟수
    private bool wasGrabbed; //지난 프레임에 잡고 있었는지
    private float startTime; //지시문이 뜬 시간
    private Color targetColor; //목표 표시 원래 색
    private string logPath; //CSV 저장 위치

    void Start()
    {
        //CSV 파일이 없으면 첫 줄(항목 이름) 만들기
        logPath = Path.Combine(Application.persistentDataPath, "surfacesnap_log.csv");
        if (!File.Exists(logPath))
            File.AppendAllText(logPath, "participant,block,condition,trial,timeSec,regrabs\n");
        Debug.Log("저장 위치 : " + logPath);

        targetColor = targetRenderer.material.color;
        grabInteractable.InjectSupportedGrabTypes(GrabTypeFlags.All); //두 조건 모두 같은 잡기
        SetGrabbable(false);
        prompt.text = "준비";
    }

    void Update()
    {
        if (Keyboard.current != null)
        {
            //1, 2 : 연습 (기록 안 함)
            if (Keyboard.current.digit1Key.wasPressedThisFrame && !blockRunning)
                StartPractice(PlacementCondition.Free);
            if (Keyboard.current.digit2Key.wasPressedThisFrame && !blockRunning)
                StartPractice(PlacementCondition.Snap);

            //Space : 첫 블록 시작
            if (Keyboard.current.spaceKey.wasPressedThisFrame && block == -1)
                BeginBlock(0);

            //N : 블록이 끝난 뒤 다음 블록 시작
            bool hasNextBlock = block >= 0 && block < order.Length - 1;
            if (Keyboard.current.nKey.wasPressedThisFrame && hasNextBlock && !blockRunning)
                BeginBlock(block + 1);
        }

        UpdateArtworkColor();
        CheckRelease();
    }

    //잡을 수 있게 / 없게
    void SetGrabbable(bool canGrab)
    {
        grabInteractable.gameObject.SetActive(canGrab);
    }

    //손이 가까이 오거나 잡으면 오브제 색 바꾸기
    void UpdateArtworkColor()
    {
        if (!grabInteractable.gameObject.activeInHierarchy)
        {
            artworkRenderer.material.color = normalColor;
            return;
        }

        if (grabInteractable.State == InteractableState.Select) artworkRenderer.material.color = selectColor;
        else if (grabInteractable.State == InteractableState.Hover) artworkRenderer.material.color = hoverColor;
        else artworkRenderer.material.color = normalColor;
    }

    //테이블을 머리 위치 기준으로 배치 (5주차와 같음)
    void PlaceStation()
    {
        Vector3 forward = head.forward;
        forward.y = 0; //고개를 숙이고 있어도 수평 방향 기준으로
        forward.Normalize();

        station.position = head.position + forward * stationDistance + Vector3.down * stationDrop;
        station.rotation = Quaternion.LookRotation(forward); //테이블이 기울지 않게 수평으로
    }

    //놓은 자리 바로 아래(또는 위)의 테이블 면 찾기
    bool FindSurfaceNear(Vector3 bottom, out Vector3 point)
    {
        //작품 밑면보다 snapRange 위에서 아래로 레이 → 떠 있어도, 파묻혀 있어도 찾음
        Ray ray = new Ray(bottom + Vector3.up * snapRange, Vector3.down);
        bool hit = tableCollider.Raycast(ray, out RaycastHit hitInfo, snapRange * 2f); //테이블 콜라이더만 검사

        point = hit ? hitInfo.point : Vector3.zero;
        return hit;
    }

    //놓는 순간 표면에 붙이고 반듯하게 세우기
    void SnapToSurface()
    {
        float halfHeight = artwork.localScale.y * 0.5f;
        Vector3 bottom = artwork.position + Vector3.down * halfHeight; //작품 밑면
        if (!FindSurfaceNear(bottom, out Vector3 surface)) return; //표면에서 멀면 그대로

        //방향은 좌우 회전만 남기고 기울기는 없앰
        Vector3 forward = artwork.forward;
        forward.y = 0;
        if (forward.sqrMagnitude < 0.001f) forward = station.forward;

        artwork.position = surface + Vector3.up * halfHeight;
        artwork.rotation = Quaternion.LookRotation(forward.normalized);
    }

    //오브제를 시작 위치에 올려두기
    void ResetArtwork()
    {
        artwork.position = startPoint.position + Vector3.up * (artwork.localScale.y * 0.5f);
        artwork.rotation = startPoint.rotation;
    }

    //연습 : 자유롭게 옮겨보기 (기록 안 함)
    void StartPractice(PlacementCondition practiceCondition)
    {
        StopAllCoroutines();
        measuring = false;
        condition = practiceCondition;
        PlaceStation();
        ResetArtwork();
        SetGrabbable(true);
        prompt.text = "연습 : 자유롭게 옮겨 보세요";
    }

    //블록 시작
    void BeginBlock(int index)
    {
        StopAllCoroutines();
        block = index;
        condition = order[block];
        PlaceStation();

        trial = 0;
        blockRunning = true;
        NextTrial();
    }

    //다음 과제 출제
    void NextTrial()
    {
        if (trial >= trialsPerBlock)
        {
            EndBlock();
            return;
        }

        trial++;
        ResetArtwork();
        SetGrabbable(true);
        prompt.text = "작품을 노란 표시 위에 올려 주세요";

        targetRenderer.material.color = targetColor;
        regrabs = 0;
        wasGrabbed = false;
        startTime = Time.realtimeSinceStartup;
        measuring = true;
    }

    //놓은 순간 처리 (연습 때도 스냅은 동작)
    void CheckRelease()
    {
        bool isGrabbed = grabInteractable.State == InteractableState.Select;

        if (wasGrabbed && !isGrabbed)
        {
            if (condition == PlacementCondition.Snap) SnapToSurface();

            if (measuring)
            {
                if (IsOnTarget()) CompleteTrial();
                else regrabs++; //목표 밖에 놓음 → 다시 잡아야 함
            }
        }

        wasGrabbed = isGrabbed;
    }

    //오브제가 목표 표시 위에 있는지
    bool IsOnTarget()
    {
        //목표 위치 기준으로 오브제가 어디에 있는지 (로컬 좌표)
        Vector3 local = targetPoint.InverseTransformPoint(artwork.position);
        float horizontal = new Vector2(local.x, local.z).magnitude; //옆으로 떨어진 거리

        return horizontal < targetRadius && local.y > -0.01f && local.y < targetHeight;
    }

    //과제 완료
    void CompleteTrial()
    {
        measuring = false;
        float taskTime = Time.realtimeSinceStartup - startTime;

        SetGrabbable(false); //쉬는 동안 잡지 못하게
        targetRenderer.material.color = new Color(0.3f, 1f, 0.4f); //완료 표시 (초록)

        WriteLog(taskTime);
        StartCoroutine(RestThenNext());
    }

    //과제 사이 쉬는 시간
    IEnumerator RestThenNext()
    {
        prompt.text = "";
        yield return new WaitForSeconds(restTime);
        NextTrial();
    }

    //블록 종료
    void EndBlock()
    {
        blockRunning = false;
        SetGrabbable(false);
        targetRenderer.material.color = targetColor;

        if (block == order.Length - 1) prompt.text = "종료";
        else prompt.text = "잠시 쉬어요";
    }

    //CSV에 한 줄 저장
    void WriteLog(float taskTime)
    {
        string line = $"{participantNumber},{block + 1},{condition},{trial},{taskTime:F3},{regrabs}";
        File.AppendAllText(logPath, line + "\n");
    }
}

using System.Collections;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

public enum LabelCondition { Fixed, Angular }

public class ResponsiveTrialManager : MonoBehaviour
{
    //참가자 설정
    [SerializeField] private int participantNumber = 1; //기록용 참가자 번호
    [SerializeField] private float restTime = 1.5f; //과제 사이 쉬는 시간

    //연결할 오브젝트
    [SerializeField] private Transform head; //CenterEyeAnchor
    [SerializeField] private RectTransform panel; //안내 패널 (PromptCanvas)
    [SerializeField] private TMP_Text panelText; //안내 패널 글자 (폰트도 여기서 가져옴)
    [SerializeField] private GameObject station; //5주차 테이블 (이번엔 끔)
    [SerializeField] private Material artworkMaterial; //작품 머티리얼

    //안내 패널 위치
    [SerializeField] private float panelDistance = 1.2f; //머리 앞 거리
    [SerializeField] private float panelDrop = 0.4f; //눈높이보다 낮추는 값 (작품을 가리지 않게)

    //레이블 크기 (시야각)
    [SerializeField] private float labelAngle = 0.7f; //레이블 글자 높이가 차지하는 시야각 (도)
    [SerializeField] private float fixedReference = 3.6f; //고정 조건 : 이 거리에서 0.7°가 되는 크기로 고정

    //바라보기 판정
    [SerializeField] private float lookAngle = 5f; //작품 방향과 시선이 이 각도 안이면 바라보는 중
    [SerializeField] private float dwellTime = 1f; //이만큼 계속 바라보면 확인

    //작품 6개 (거리별 2개, 좌우 각도)
    private float[] distances = { 1.2f, 1.2f, 3.6f, 3.6f, 7.6f, 7.6f };
    private float[] angles = { -40f, 25f, -15f, 40f, -28f, 10f };
    private string[] titles = { "새벽", "파도", "숲길", "별빛", "안개", "바람" };
    private Color artworkColor = new Color(0.55f, 0.55f, 0.6f); //모든 작품 같은 색 → 레이블로만 구분

    //블록 순서 (ABBA : 고정 → 각도 스케일링 → 각도 스케일링 → 고정)
    private LabelCondition[] order = { LabelCondition.Fixed, LabelCondition.Angular, LabelCondition.Angular, LabelCondition.Fixed };

    //찾을 작품 (작품 번호, 거리마다 1개씩)
    //0, 1블록은 앞 3개, 2, 3블록은 뒤 3개 → 두 조건 모두 6개 작품을 한 번씩
    private int[] targets = { 4, 1, 2, 3, 5, 0 };

    //블록마다 이름을 다른 작품으로 옮김 → 위치를 외워서 찾지 못하게
    private int[] titleShift = { 0, 2, 4, 1 };

    //진행 상태
    private int block = -1; //몇 번째 블록인지 (-1 : 시작 전, 0 ~ 3)
    private bool blockRunning; //블록 진행 중인지
    private bool measuring; //과제 측정 중인지
    private LabelCondition condition; //지금 레이블 방식

    //과제 기록
    private int trial; //블록 안에서 몇 번째 과제인지
    private int target; //찾을 작품 번호
    private int looking = -1; //지금 바라보는 작품 (-1 : 없음)
    private float dwell; //지금 작품을 바라본 시간
    private int wrongLooks; //다른 작품을 1초 바라본 횟수
    private float startTime; //지시문이 뜬 시간
    private string logPath; //CSV 저장 위치

    //작품과 레이블
    private Transform[] artworks = new Transform[6];
    private Renderer[] artworkRenderers = new Renderer[6];
    private TextMeshPro[] labels = new TextMeshPro[6];
    private float[] textHeights = new float[6]; //scale 1일 때 글자 높이

    void Start()
    {
        //CSV 파일이 없으면 첫 줄(항목 이름) 만들기
        logPath = Path.Combine(Application.persistentDataPath, "responsive_log.csv");
        if (!File.Exists(logPath))
            File.AppendAllText(logPath, "participant,block,condition,trial,title,distance,timeSec,wrongLooks\n");
        Debug.Log("저장 위치 : " + logPath);

        //패널을 테이블에서 떼어내고, 테이블은 끔 (8주차와 같음)
        panel.SetParent(null, true);
        panel.localScale = Vector3.one * 0.001f;
        panel.sizeDelta = new Vector2(700, 200);
        station.SetActive(false);

        CreateArtworks();
        panelText.text = "준비";
        PlacePanel();
    }

    void Update()
    {
        if (Keyboard.current != null)
        {
            //1, 2 : 연습 (기록 안 함)
            if (Keyboard.current.digit1Key.wasPressedThisFrame && !blockRunning)
                StartPractice(LabelCondition.Fixed);
            if (Keyboard.current.digit2Key.wasPressedThisFrame && !blockRunning)
                StartPractice(LabelCondition.Angular);

            //Space : 첫 블록 시작
            if (Keyboard.current.spaceKey.wasPressedThisFrame && block == -1)
                BeginBlock(0);

            //N : 블록이 끝난 뒤 다음 블록 시작
            bool hasNextBlock = block >= 0 && block < order.Length - 1;
            if (Keyboard.current.nKey.wasPressedThisFrame && hasNextBlock && !blockRunning)
                BeginBlock(block + 1);
        }

        UpdateLabels();

        if (measuring)
            CheckLook();
    }

    //작품 6개와 레이블 만들기
    void CreateArtworks()
    {
        for (int i = 0; i < 6; i++)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Artwork_" + i;
            Destroy(cube.GetComponent<Collider>());
            artworkRenderers[i] = cube.GetComponent<Renderer>();
            artworkRenderers[i].material = artworkMaterial;
            artworkRenderers[i].material.color = artworkColor;
            artworks[i] = cube.transform;

            GameObject labelObject = new GameObject("Label_" + i);
            labels[i] = labelObject.AddComponent<TextMeshPro>();
            labels[i].font = panelText.font; //한글이 들어 있는 폰트
            labels[i].fontSize = 10;
            labels[i].alignment = TextAlignmentOptions.Center;
            labels[i].rectTransform.sizeDelta = new Vector2(20, 5); //줄바꿈 안 되게 넉넉히
        }
    }

    //작품을 머리 기준으로 놓기 (블록이 시작될 때)
    void PlaceArtworks()
    {
        Vector3 forward = FlatForward();
        for (int i = 0; i < 6; i++)
        {
            Vector3 dir = Quaternion.Euler(0, angles[i], 0) * forward;
            Vector3 pos = head.position + dir * distances[i];

            //작품은 거리에 상관없이 같은 크기로 보이게 (시야각 10°)
            float size = SizeForAngle(10f, distances[i]);
            artworks[i].position = pos;
            artworks[i].rotation = Quaternion.LookRotation(dir);
            artworks[i].localScale = Vector3.one * size;
            artworkRenderers[i].material.color = artworkColor;

            //레이블은 작품 바로 아래
            labels[i].transform.position = pos + Vector3.down * (size * 0.5f + size * 0.15f);
        }
    }

    //이번 블록의 작품 이름 정하기
    void SetTitles(int shift)
    {
        for (int i = 0; i < 6; i++)
        {
            labels[i].text = titles[(i + shift) % 6];
            labels[i].transform.localScale = Vector3.one;
            labels[i].ForceMeshUpdate();
            textHeights[i] = labels[i].textBounds.size.y; //scale 1일 때 글자 높이
        }
    }

    //레이블 크기와 방향 (매 프레임)
    void UpdateLabels()
    {
        for (int i = 0; i < 6; i++)
        {
            if (textHeights[i] <= 0) continue;

            //고정 : 3.6m 기준 크기 그대로 / 각도 스케일링 : 지금 거리에서 0.7°가 되게
            float distance = condition == LabelCondition.Fixed
                ? fixedReference
                : Vector3.Distance(head.position, labels[i].transform.position);

            float height = SizeForAngle(labelAngle, distance);
            labels[i].transform.localScale = Vector3.one * (height / textHeights[i]);

            //레이블이 머리를 바라보게 (글자가 읽히는 방향)
            Vector3 toLabel = labels[i].transform.position - head.position;
            toLabel.y = 0;
            labels[i].transform.rotation = Quaternion.LookRotation(toLabel);
        }
    }

    //거리 d에서 시야각 angle이 되는 크기
    float SizeForAngle(float angle, float distance)
    {
        return 2f * distance * Mathf.Tan(angle * 0.5f * Mathf.Deg2Rad);
    }

    //안내 패널을 머리 정면 아래쪽에 놓기
    void PlacePanel()
    {
        panel.position = head.position + FlatForward() * panelDistance + Vector3.down * panelDrop;
        Vector3 toPanel = panel.position - head.position;
        toPanel.y = 0;
        panel.rotation = Quaternion.LookRotation(toPanel);
    }

    //고개를 숙여도 수평 방향 기준으로
    Vector3 FlatForward()
    {
        Vector3 forward = head.forward;
        forward.y = 0;
        return forward.normalized;
    }

    //연습 : 둘러보며 이름 읽기 (기록 안 함)
    void StartPractice(LabelCondition practiceCondition)
    {
        StopAllCoroutines();
        measuring = false;
        condition = practiceCondition;
        SetTitles(3); //본 블록과 다른 배치
        PlaceArtworks();
        PlacePanel();
        panelText.text = "연습 : 둘러보며 작품 이름을 읽어 보세요";
    }

    //블록 시작
    void BeginBlock(int index)
    {
        StopAllCoroutines();
        block = index;
        condition = order[block];
        SetTitles(titleShift[block]);
        PlaceArtworks();

        trial = 0;
        blockRunning = true;
        NextTrial();
    }

    //다음 과제 출제
    void NextTrial()
    {
        if (trial >= 3)
        {
            EndBlock();
            return;
        }

        int setStart = block < 2 ? 0 : 3; //0, 1블록은 앞 3개, 2, 3블록은 뒤 3개
        target = targets[setStart + trial];
        trial++;

        PlacePanel();
        panelText.text = $"「{labels[target].text}」 작품을 찾아\n잠시 바라봐 주세요";

        looking = -1;
        dwell = 0;
        wrongLooks = 0;
        startTime = Time.realtimeSinceStartup;
        measuring = true;
    }

    //바라보는 작품 확인
    void CheckLook()
    {
        //시선에 가장 가까운 작품 찾기 (lookAngle 안에서)
        int current = -1;
        float best = lookAngle;
        for (int i = 0; i < 6; i++)
        {
            float angle = Vector3.Angle(head.forward, artworks[i].position - head.position);
            if (angle < best)
            {
                best = angle;
                current = i;
            }
        }

        //다른 작품으로 바뀌면 처음부터
        if (current != looking)
        {
            if (looking >= 0) artworkRenderers[looking].material.color = artworkColor;
            looking = current;
            dwell = 0;
        }
        if (looking < 0) return;

        //바라보는 동안 점점 밝아짐 (모든 작품 같은 피드백)
        dwell += Time.deltaTime;
        float t = Mathf.Clamp01(dwell / dwellTime) * 0.6f;
        artworkRenderers[looking].material.color = Color.Lerp(artworkColor, Color.white, t);

        if (dwell < dwellTime) return;

        artworkRenderers[looking].material.color = artworkColor;
        if (looking == target)
        {
            CompleteTrial();
        }
        else
        {
            wrongLooks++; //다른 작품을 1초 바라봄
            looking = -1;
            dwell = 0;
        }
    }

    //과제 완료
    void CompleteTrial()
    {
        measuring = false;
        float taskTime = Time.realtimeSinceStartup - startTime;
        panelText.text = "완료";

        WriteLog(taskTime);
        StartCoroutine(RestThenNext());
    }

    //과제 사이 쉬는 시간
    IEnumerator RestThenNext()
    {
        yield return new WaitForSeconds(restTime);
        NextTrial();
    }

    //블록 종료
    void EndBlock()
    {
        blockRunning = false;
        PlacePanel();

        if (block == order.Length - 1) panelText.text = "종료";
        else panelText.text = "잠시 쉬어요";
    }

    //CSV에 한 줄 저장
    void WriteLog(float taskTime)
    {
        string line = $"{participantNumber},{block + 1},{condition},{trial},{labels[target].text},{distances[target]},{taskTime:F3},{wrongLooks}";
        File.AppendAllText(logPath, line + "\n");
    }
}

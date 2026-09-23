using System.Text.RegularExpressions;

namespace EzShot.ImageEditing.ShareX;

// 고정 원본의 효과와 매개변수를 한국어로 표시하며 빠진 번역은 검증에서 드러냅니다.
internal static class ShareXEffectLocalization
{
    private static readonly IReadOnlyDictionary<string, string> Names = Parse("""
        auto_crop_image|자동 자르기
        displacement_map|변위 맵
        anaglyph_3d|적청 입체 영상
        crop_image|이미지 자르기
        add_noise|노이즈 추가
        fisheye_lens|어안 렌즈
        cylinder_wrap|원통 말기
        flip|뒤집기
        flip_horizontal|좌우 뒤집기
        ascii_art|문자 그림
        anime_speed_lines|만화 속도선
        confetti|색종이 조각
        fold_crease_warp|접힌 자국
        anamorphic_lens_flare|가로 렌즈 플레어
        art_deco_border|아르데코 테두리
        block_glitch|블록 손상
        flip_vertical|상하 뒤집기
        glass_sphere|유리 구슬
        bloom|밝은 빛 번짐
        draw_background|배경
        bevel|경사진 테두리
        blood_splash|핏방울
        blueprint_drawing|청사진
        blur|흐림
        draw_checkerboard|체크 격자
        draw_background_image|배경 이미지
        liquify_push_smudge|밀기·문지르기
        kaleidoscope|만화경
        page_curl|종이 말림
        mirror_tiles|거울 타일
        alpha|불투명도
        border|테두리
        candy_cane_border|사탕 줄무늬 테두리
        brick_wall_border|벽돌 테두리
        draw_image|이미지 삽입
        cartoon_sticker_cutout|만화 스티커
        perspective_warp|원근 변형
        auto_contrast|자동 대비
        pinch_bulge|오목·볼록
        polar_warp|극좌표 변형
        resize_canvas|캔버스 크기
        resize_image|이미지 크기
        black_and_white|흑백 이진화
        chain_link_border|철망 테두리
        ripple_refraction|잔물결 굴절
        draw_line|직선
        celtic_knot_border|매듭 테두리
        draw_particles|입자
        brightness|밝기
        rotate_180|180도 회전
        chalk_drawing|분필 그림
        channel_swap|색상 채널 교환
        draw_shape|도형
        rotate_3d|입체 회전
        rotate_3d_box|입체 상자
        chromatic_aberration|색수차
        rotate_90_clockwise|오른쪽 90도 회전
        fake_cursor|커서 삽입
        rotate_90_counter_clockwise|왼쪽 90도 회전
        clarity|명료도
        draw_text|텍스트
        chrome_metallic_border|크롬 금속 테두리
        gradient_overlay|그라데이션 덧입히기
        color_balance|색상 균형
        rotate_custom_angle|회전
        snowflakes|눈송이
        text_watermark|텍스트 워터마크
        circuit_board_border|회로 기판 테두리
        rounded_corners|둥근 모서리
        colorize|색조 입히기
        claymation_texture|점토 질감
        scale|배율 변경
        color_depth|색상 수 줄이기
        clouds|구름
        color_matrix|색상 행렬
        contrast|대비
        skew|기울이기
        color_halftone|색상 망점
        color_splash|선택 색상 강조
        cross_process|교차 현상
        symmetry|대칭
        convolution_matrix|회선 행렬
        dehaze|안개 제거
        tile_repeat|타일 반복
        crimson_border|진홍색 테두리
        duotone_gradient_map|이중 색조·그라데이션 맵
        tile_shuffle|타일 섞기
        crosshatch|교차 빗금
        crt|브라운관
        twirl|소용돌이
        wave_distortion|물결 왜곡
        crystalize_shards|결정 조각
        crystal_prism|수정 프리즘
        cyanotype|청색 인화
        film_emulation|필름 재현
        exposure|노출
        datamosh_smear|영상 손상 번짐
        grayscale|회색조
        diamond_pixelate|마름모 모자이크
        hue|색상
        gamma|감마
        disposable_camera|일회용 카메라
        dithering|디더링
        invert|색상 반전
        levels|레벨
        dot_matrix|점 행렬
        lomo|로모 카메라
        double_exposure|이중 노출
        dream_glow|몽환적 빛 번짐
        edge_detect|윤곽 검출
        replace_color|색상 바꾸기
        edge_feather|가장자리 부드럽게
        embroidery|자수
        emboss|돋을새김
        posterize|포스터화
        etched_glass|무늬 유리
        fake_hair|머리카락
        engraving|새김 무늬
        polaroid|즉석 사진 색감
        vibrance|생동감
        film_grain|필름 입자
        solarize|부분 색상 반전
        film_strip_frame|필름 테두리
        frosted_glass|서리 유리
        shadows_highlights|어두운 영역·밝은 영역
        threshold|임계값
        sepia|세피아
        frosted_glass_ice_edges|서리 유리·얼음 가장자리
        frost_ice_border|서리·얼음 테두리
        saturation|채도
        ghost_trail|잔상 궤적
        temperature_tint|색온도·색조
        glare|눈부심
        gaussian_blur|가우시안 흐림
        split_toning|분할 색조
        glitch_shift|화면 어긋남
        glow|빛 번짐
        golden_border|금색 테두리
        gradient_fade_border|그라데이션 테두리
        halation|필름 빛 번짐
        halftone|망점
        heat_haze_refraction|아지랑이 굴절
        heat_map|열 분포 색상
        hexagonal_pixelate|육각 모자이크
        hologram_scan|홀로그램 주사선
        holographic_foil_shimmer|홀로그램 반짝임
        ink_splatter_drips|잉크 튀김·흐름
        infrared_false_color|적외선 모의 색상
        lava_molten_border|용암 테두리
        jpeg_artifact|압축 손상
        inner_shadow|안쪽 그림자
        liquid_mercury|액체 금속
        liquid_glass|액체 유리
        light_leak|빛샘
        lens_blur|렌즈 흐림·보케
        luminance_contour_lines|밝기 등고선
        mean_removal|평균 제거 선명화
        macos_window|맥 창 테두리
        marble_border|대리석 테두리
        matrix_digital_rain|디지털 문자 비
        minecraft_grass|블록 잔디
        mosaic_polygon|다각형 모자이크
        median_filter|중앙값 필터
        miniature|미니어처
        nebula_starfield|성운과 별
        mosaic_tile_border|모자이크 타일 테두리
        motion_blur|이동 흐림
        neon_edge_glow|네온 윤곽
        neon_glow_border|네온 테두리
        night_vision|야간 투시
        oil_slick_interference|기름막 간섭
        old_camera_flash_burn|오래된 카메라 빛 번짐
        oil_paint|유화
        ornate_scroll_border|장식 덩굴 테두리
        outline|외곽선
        palette_map|색상표 적용
        paper_stencil_mask|종이 판화 마스크
        pencil_sketch|연필 스케치
        perlin_noise|펄린 노이즈
        pixelate|모자이크
        retro_sunset|복고풍 일몰
        remove_background|배경색 제거
        reflection|반사
        rainy_window|빗물 창문
        rainbow_border|무지개 테두리
        radial_rainbow|방사형 무지개
        pop_art_grid|팝아트 격자
        polaroid_frame|즉석 사진 테두리
        pointillism|점묘화
        plasma_energy_arcs|플라스마 번개
        pixel_sorting|픽셀 정렬
        stained_glass_border|색유리 테두리
        riso_print|리소 인쇄
        snowfall_depth_fog|눈과 원근 안개
        slice|조각 나누기
        spin_blur|회전 흐림
        smooth|부드럽게
        rgb_split|색상 채널 분리
        sharpen|선명하게
        smoke_overlay|연기 덧입히기
        soft_diffusion|부드러운 빛 확산
        sobel_edge|소벨 윤곽
        triangle_pixelate|삼각 모자이크
        shadow|그림자
        starfield_border|별빛 테두리
        stripe_overlay|줄무늬 덧입히기
        scanline|주사선
        torn_edge|찢어진 가장자리
        stained_glass|색유리
        rust_corrosion|녹·부식
        star_filter|별빛 필터
        tilt_shift|틸트 시프트
        surface_blur|표면 흐림
        rope_border|밧줄 테두리
        watercolor_border|수채화 테두리
        thermal_vision|열화상
        vhs_tape_damage|비디오테이프 손상
        tv_static|텔레비전 잡음
        voronoi_mosaic|보로노이 모자이크
        unsharp_mask|언샤프 마스크
        windows11_window|윈도우 11 창 테두리
        vintage_print_damage|오래된 인쇄 손상
        wind_streaks|바람 줄무늬
        x_ray_scan|엑스레이
        woodcut_print|목판화
        wet_plate_collodion|습판 사진
        watercolor_kuwahara|수채화·쿠와하라
        vignette|비네트
        wooden_frame|나무 액자
        zigzag_border|지그재그 테두리
        zoom_blur|확대 흐림
        wave_edge|물결 가장자리
        """);

    private static readonly IReadOnlyDictionary<string, string> Labels = Parse("""
        Black & White|흑백
        Maintain aspect ratio|원본 비율 유지
        Use source color|원본 색상 사용
        No overlap|겹침 방지
        No overlap offset|겹침 방지 간격
        Mirror alternate columns|교차 열 뒤집기
        Mirror alternate rows|교차 행 뒤집기
        Bits per channel|채널당 비트 수
        Draw text shadow|텍스트 그림자 표시
        Draw background|배경 표시
        Fill background|배경 채우기
        Draw border|테두리 표시
        Draw Edges|윤곽 표시
        Show Grid|격자 표시
        Font family|글꼴
        Font size|글자 크기
        Light angle|빛의 각도
        Dash style|선 종류
        Center protection (%)|중앙 보호 (%)
        Soft knee|임계 부근 완화
        Auto hide|자동 숨기기
        Auto resize|자동 크기 조절
        Outline only|외곽선만
        1-bit B&W|1비트 흑백
        Absolute size|절대 크기
        Amber / Blue|호박색·파랑
        Bayer 4x4|베이어 4×4
        Cartesian to polar|직교 좌표에서 극좌표로
        Classic|클래식
        Cool|차가운 색감
        Cross processed|교차 현상
        Diamond|마름모
        Don't resize|크기 유지
        Faded|바랜 색감
        Floyd-Steinberg|플로이드·스타인버그
        Grayscale 4|4단계 회색조
        Hexagon|육각형
        High quality bicubic|고품질 이중 삼차
        High quality bilinear|고품질 이중 선형
        Inside|안쪽
        Middle center|중앙
        Middle left|왼쪽 중앙
        Middle right|오른쪽 중앙
        Outside|바깥쪽
        Percentage of canvas|캔버스 기준 비율
        Percentage of watermark|워터마크 기준 비율
        Polar to Cartesian|극좌표에서 직교 좌표로
        Radial|방사형
        Rotate B→G→R|파랑→초록→빨강 교환
        Rotate R→G→B|빨강→초록→파랑 교환
        Source copy|원본 교체
        Source over|원본 위 합성
        Warm|따뜻한 색감
        Web safe 216|웹 기본 216색
        """);

    private static readonly IReadOnlyDictionary<string, string> Words = Parse("""
        accent|강조
        stripe|줄무늬
        alpha|불투명도
        amount|정도
        amplitude|진폭
        angle|각도
        offset|이동
        arc|호
        density|밀도
        auto|자동
        hide|숨기기
        resize|크기 조절
        back|배경
        background|배경
        color|색상
        dim|어둡기
        fade|흐려짐
        mix|혼합
        strength|강도
        balance|균형
        band|띠
        count|수
        base|기본
        bevel|경사
        bleed|번짐
        blend|혼합
        opacity|불투명도
        block|블록
        size|크기
        blur|흐림
        radius|반경
        board|기판
        bold|굵게
        border|테두리
        width|너비
        bottom|아래
        left|왼쪽
        right|오른쪽
        brick|벽돌
        bright|밝은
        star|별
        glow|빛 번짐
        brightness|밝기
        threshold|임계값
        caption|설명
        cell|셀
        center|중앙
        percentage|비율
        chalk|분필
        channel|채널
        shift|이동
        split|분리
        character|문자
        set|집합
        chroma|색상
        chunk|조각
        clip|제한
        percent|비율
        boost|증가
        levels|단계
        variation|변화
        variety|다양성
        columns|열 수
        compositing|합성
        mode|방식
        compression|압축
        contrast|대비
        softening|완화
        copies|복제 수
        corner|모서리
        corrosion|부식
        corruption|손상
        coverage|적용 비율
        crack|균열
        crystallization|결정화
        curl|말림
        depth|깊이
        curliness|구불거림
        curvature|곡률
        curved|휘어진
        edges|가장자리
        dark|어두운
        darkness|어둡기
        detail|세부
        direction|방향
        dirt|흙
        rows|행 수
        dispersion|분산
        distance|거리
        distortion|왜곡
        dot|점
        scale|배율
        softness|부드러움
        double|이중
        tube|관
        drift|흐름
        drip|흘러내림
        length|길이
        droplet|물방울
        dust|먼지
        edge|가장자리
        burn|빛바램
        feather|경계 부드러움
        overlap|겹침
        roughness|거칠기
        shading|음영
        start|시작
        thickness|굵기
        wear|마모
        ember|불씨
        sparks|불꽃
        end|끝
        energy|에너지
        engrave|새기기
        exposure|노출
        fabric|천
        facet|단면
        factor|계수
        falloff|감쇠
        fan|부채꼴
        rays|광선
        spacing|간격
        fiber|섬유
        fill|채우기
        flake|눈송이
        flash|섬광
        flow|흐름
        fluidity|유동성
        focus|초점
        position|위치
        fog|안개
        height|높이
        fold|접힘
        foliage|나뭇잎
        frame|액자
        frequency|빈도
        frost|서리
        gamma|감마
        gap|간격
        ghost|잔상
        reduction|제거
        ghosting|잔상
        glass|유리
        glitch|손상
        gloss|광택
        intensity|강도
        grain|입자
        grass|잔디
        grid|격자
        grout|줄눈
        hair|머리카락
        bias|치우침
        highlight|밝은 영역
        bloom|빛 번짐
        tint|색조
        highlights|밝은 영역
        cyan|청록
        red|빨강
        magenta|자홍
        green|초록
        yellow|노랑
        blue|파랑
        hole|구멍
        horizontal|가로
        lines|선
        horizontally|좌우
        hue|색상
        ice|얼음
        sparkle|반짝임
        image|이미지
        file|파일
        path|경로
        folder|폴더
        location|위치
        ink|잉크
        noise|노이즈
        inner|안쪽
        line|선
        stepped|계단식
        input|입력
        black|검정
        white|흰색
        interpolation|보간
        invert|반전
        mask|마스크
        irregularity|불규칙성
        italic|기울임꼴
        jitter|흔들림
        knot|매듭
        lava|용암
        layer|레이어
        lead|납선
        light|빛
        luminance|명도
        influence|영향
        map|맵
        max|최대
        displacement|변위
        span|구간
        method|방법
        metric|측정 기준
        mid|중간
        midtone|중간톤
        midtones|중간톤
        min|최소
        mist|안개
        monochrome|단색
        mortar|모르타르
        nebula|성운
        neon|네온
        octaves|옥타브
        orientation|방향
        ornament|장식
        outer|바깥
        outline|외곽선
        strands|가닥
        output|출력
        padding|여백
        top|위
        palette|색상표
        panel|패널
        paper|종이
        texture|질감
        pencil|연필
        persistence|지속성
        phase|위상
        pitting|패임
        placement|배치
        plate|판
        stains|얼룩
        preset|프리셋
        rain|비
        random|무작위
        randomness|무작위성
        range|범위
        ray|광선
        reflection|반사
        reflectivity|반사율
        refraction|굴절
        relief|요철
        replace|교체
        ringing|테두리 울림
        ripple|잔물결
        rock|암석
        rope|밧줄
        rotate|회전
        flip|뒤집기
        rotation|회전
        rotations|회전 수
        rounded|둥근
        corners|모서리
        samples|표본 수
        saturation|채도
        scanline|주사선
        scanlines|주사선
        scratch|긁힘
        scratches|긁힘
        segments|구간 수
        sensitivity|민감도
        separation|분리
        sepia|세피아
        serpentine|왕복 방향
        shadow|그림자
        shadows|어두운 영역
        shape|도형
        shard|파편
        shine|광택
        side|옆면
        strips|띠
        silvering|은빛
        skew|기울이기
        sky|하늘
        darkening|어둡기
        smear|번짐
        smoothness|매끄러움
        smudge|문지르기
        snow|눈
        sort|정렬
        probability|확률
        source|원본
        specular|정반사
        splash|튀김
        spread|퍼짐
        stain|얼룩
        stencil|판화
        sticker|스티커
        stitch|바늘땀
        strand|가닥
        streak|줄무늬
        streaks|줄무늬
        sunlight|햇빛
        swap|교환
        target|대상
        teeth|톱니
        temperature|색온도
        text|텍스트
        high|상한
        low|하한
        tile|타일
        title|제목
        tolerance|허용 범위
        tone|톤
        trace|배선
        tracking|추적
        trail|궤적
        transparency|투명도
        turbulence|난류
        twinkle|깜빡임
        twist|꼬임
        type|유형
        vein|결 무늬
        vertically|상하
        vertical|세로
        vignette|비네트
        warmth|따뜻함
        wash|물감
        wavelength|파장
        wet|젖은
        wind|바람
        wire|철사
        wood|나무
        zoom|확대
        none|없음
        normal|일반
        default|기본
        solid|실선
        dotted|점선
        dashed|파선
        dash|파선
        square|정사각형
        rectangle|사각형
        ellipse|타원
        circle|원형
        triangle|삼각형
        nearest|최근접
        neighbor|이웃
        bilinear|이중 선형
        bicubic|이중 삼차
        linear|선형
        cubic|삼차
        smooth|부드럽게
        sharpen|선명하게
        custom|직접 설정
        all|모두
        both|양쪽
        transparent|투명
        clockwise|시계 방향
        counterclockwise|반시계 방향
        lefttoright|왼쪽에서 오른쪽
        righttoleft|오른쪽에서 왼쪽
        stretch|늘리기
        fit|맞춤
        cover|채우기
        wrap|말기
        clamp|가장자리 고정
        mirror|거울
        repeat|반복
        """);

    // 효과 식별자의 번역 누락을 조용히 숨기지 않습니다.
    public static string EffectName(string id) => Names.TryGetValue(id, out var value)
        ? value : throw new InvalidOperationException($"효과 이름 번역 누락: {id}");

    // 고정된 기술 용어와 좌표 기호를 사용해 원본 속성 이름을 변환합니다.
    public static string Translate(string label)
    {
        if (Labels.TryGetValue(label, out var exact)) return exact;
        if (Regex.IsMatch(label, "^[RGBA][rgbao]$")) return label;
        return Regex.Replace(label, "[A-Za-z]+", match =>
        {
            if (Words.TryGetValue(match.Value, out var word)) return word;
            if (match.Value is "X" or "Y" or "Z" or "A" or "B" or "RGB" or "RGBA" or "px") return match.Value;
            throw new InvalidOperationException($"효과 설정 번역 누락: {label} ({match.Value})");
        });
    }

    // 명시적으로 작성한 대응표를 대소문자 구분 없는 사전으로 읽습니다.
    private static IReadOnlyDictionary<string, string> Parse(string text) => text
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.Split('|', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);
}

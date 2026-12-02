using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 검증을 마친 같은 프로젝트의 복수 삽입 결과를 실행 취소 한 건으로 확정한다.
    public bool CommitImport(VideoTimelineProject expected, VideoTimelineProject candidate)
    {
        if (!ReferenceEquals(project, expected) || candidate.ProjectId != project.ProjectId)
            throw new InvalidOperationException("가져오는 동안 편집본이 변경되었습니다.");
        return Commit(candidate);
    }
}

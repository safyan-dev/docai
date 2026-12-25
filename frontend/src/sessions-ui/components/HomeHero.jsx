import { UPLOAD_ACCEPT } from "../lib/uploads.js";
import { PlusIcon } from "./Icons.jsx";

export default function HomeHero({ uploadFiles, docCount, readyCount }) {
  const atCap = docCount >= 5;

  return (
    <section className="home-hero" aria-labelledby="home-hero-title">
      <p className="home-eyebrow">Upload → ready → ask</p>
      <h2 id="home-hero-title" className="home-title">
        Ask your documents anything
      </h2>
      <p className="home-lead">
        Add up to five documents (text, PDF, Office). When they are ready, ask a quick factual question
        or request a cited report across the whole chat.
      </p>
      <div className="home-actions">
        <label className={"home-upload" + (atCap ? " disabled" : "")}>
          <PlusIcon />
          {atCap ? "Five documents max" : "Upload documents"}
          <input
            type="file"
            multiple
            disabled={atCap}
            accept={UPLOAD_ACCEPT}
            onChange={e => {
              if (e.target.files?.length) uploadFiles(e.target.files);
              e.target.value = "";
            }}
          />
        </label>
        {readyCount > 0 && (
          <p className="home-ready" role="status">
            {readyCount} document{readyCount === 1 ? "" : "s"} ready — type a question below.
          </p>
        )}
      </div>
    </section>
  );
}
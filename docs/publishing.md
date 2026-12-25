---
layout: default
title: Publishing these docs
---

# Publishing these docs

The documentation lives in the repository's `docs` folder and is built with
GitHub Pages and Jekyll. The included workflow builds and deploys the site
when documentation changes are pushed to `main`, or when manually started.

To publish it, a repository administrator must:

1. Commit and push the documentation and workflow to `main`.
2. In GitHub repository **Settings > Pages**, choose **GitHub Actions** as
   the build and deployment source.
3. Run the **Deploy documentation** workflow if it did not run after setup.
4. Check the workflow result and the Pages URL in the repository settings.

The configured project-site URL is
`https://cleclair-sudo.github.io/CLM-Computer-Management/`. If the repository
is renamed or moved, update `url` and `baseurl` in `docs/_config.yml`.
Publishing is not automatic until the repository is configured and the
changes are pushed.

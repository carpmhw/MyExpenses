<!-- 內距由 --card-padding 決定，緊湊密度時縮小；頁面仍可用 max-md:p-3 等 utility 覆寫。 -->
<template>
  <div class="bg-bg-card rounded-2xl border border-border-default p-(--card-padding)">
    <slot />
  </div>
</template>
